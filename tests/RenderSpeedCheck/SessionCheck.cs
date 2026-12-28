using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SessionCheck {
    internal static async Task Run(string? encoder,Action<bool,string> check){
        string workspace=Path.GetFullPath(Path.GetTempPath());
        if(Path.GetPathRoot(workspace)==Path.GetPathRoot(Environment.SystemDirectory))
            throw new InvalidOperationException("请将本次测试 TEMP 和 TMP 设为非系统盘 NTFS 临时目录。");
        using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=budget.Token;
        var dir=Directory.CreateTempSubdirectory("Xuji-TailReuse-");
        string FileAt(string name)=>Path.Combine(dir.FullName,name);
        try{
            RuntimePaths.TestDirectory=Directory.CreateDirectory(FileAt("data")).FullName;
            var exe=FileAt("fixture.dat");
            File.WriteAllText(exe,"fixture-a");
            var stamp=File.GetLastWriteTimeUtc(exe);
            string digest=new string('A',64);
            var left=new MediaInfo(10,1920,1080,true,"yuv420p"){
                NominalFrameRate="24000/1001",TimeScale=90000,VideoCodec="h264",AudioCodec="aac",
                AudioRate="48000",Channels=2,AudioLayout="stereo",AudioProfile="LC"
            };
            using var cache=new RunTailBuffer();
            Task<RunTailBuffer.Lease?> Get(MediaInfo? media=null,string? hash=null,RenderSpeed speed=RenderSpeed.Fast,int cq=26,
                CancellationToken? token=null)=>cache.AcquireAsync(hash??digest,exe,media??left,speed,cq,dir.FullName,token??ct);
            async Task<RunTailBuffer.Lease> Require(MediaInfo? media=null,string? hash=null,RenderSpeed speed=RenderSpeed.Fast,int cq=26)
                =>await Get(media,hash,speed,cq)??throw new Exception("测试盘未满足 NTFS 可用空间要求。");
            string adapted=FileAt("adapted.mp4");
            string TempName()=>Directory.EnumerateFiles(dir.FullName,".xuji-tail-*.tmp").Single();
            void Remember(RunTailBuffer.Lease render,long size){
                using(var data=new FileStream(adapted,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    data.WriteByte(17);
                    data.SetLength(size);
                }
                render.PinNew(adapted);
                render.Remember();
                check(!File.Exists(adapted),"通过验证的临时文件已转为本轮只读持有");
            }
            check(!RunTailBuffer.Fits(0,long.MaxValue)&&!RunTailBuffer.Fits(RunTailBuffer.Limit+1,long.MaxValue)&&
                !RunTailBuffer.Fits(4096,RunTailBuffer.Reserve-1)&&RunTailBuffer.Fits(1072L*1024*1024,RunTailBuffer.Reserve),
                "拒绝空片、超限与低空间，允许 1072 MiB 片尾");
            const long large=193L*1024*1024;
            RunTailBuffer.Key original;
            Task<RunTailBuffer.Lease?> pending;
            using(var fresh=await Require()){
                original=fresh.Recipe;
                check(!fresh.TryReuse(adapted),"无已验证输出时禁复用");
                using var cancel=new CancellationTokenSource();
                var waiting=Get(token:cancel.Token);
                check(!waiting.IsCompleted,"同规格同时请求等待首份验证");
                cancel.Cancel();
                try{using var unexpected=await waiting;throw new Exception("等待未被取消");}
                catch(OperationCanceledException){check(true,"取消等待不影响另一个任务");}
                pending=Get();
                using(var other=await Require(cq:25))check(other.Recipe!=original,"不同 CQ 可以并发");
                Remember(fresh,large);
            }
            using(var hit=await pending){
                check(hit!=null&&hit.TryReuse(adapted)&&new FileInfo(adapted).Length==large,"超过旧 192 MiB 上限的片尾直接复用");
                check(new FileInfo(TempName()).Length==large&&File.OpenRead(adapted) is {} read&&Readable(read),
                    "原缓存与临时入口均在，临时入口可供媒体工具读取");
                try{using var writer=File.OpenWrite(adapted);throw new Exception("复用中允许改写");}
                catch(IOException){check(true,"复用中拒绝并发改写");}
                hit!.ReleaseInput();
                check(!File.Exists(adapted),"拼接结束立即移除入口，无整片副本残留");
            }
            static bool Readable(FileStream s){using(s)return s.ReadByte()==17;}
            foreach(var media in new[]{left with{Width=1280},left with{Height=720},left with{VideoCodec="hevc"},
                left with{PixelFormat="nv12"},left with{NominalFrameRate="24/1"},left with{TimeScale=24000},
                left with{AudioRate="44100"},left with{Channels=1},left with{AudioLayout="mono"},left with{AudioCodec="ac3"},
                left with{AudioProfile="HE"}}){
                using var changed=await Require(media);
                check(changed.Recipe!=original&&!changed.TryReuse(adapted),"变更媒体轨道或目标参数后不命中");
            }
            using(var changed=await Require(hash:new string('E',64)))check(!changed.TryReuse(adapted),"片尾换源不命中");
            using(var changed=await Require(speed:RenderSpeed.Quality))check(!changed.TryReuse(adapted),"速度档位变化不命中");
            using(var changed=await Require(cq:24))check(!changed.TryReuse(adapted),"CQ 变化不命中");
            File.WriteAllText(exe,"fixture-b");File.SetLastWriteTimeUtc(exe,stamp);
            using(var changed=await Require())check(!changed.TryReuse(adapted)&&changed.Recipe.EncoderHash!=original.EncoderHash,
                "编码器同名等长同时间戳，字节替换仍不命中");
            File.WriteAllText(exe,"fixture-a");
            using(var other=await Require(cq:25))Remember(other,1024);
            using(var again=await Require())check(again.TryReuse(adapted),"快速版与长版轮换仍保留已验证规格");
            check(!File.Exists(adapted),"异常退出租用作用域移除临时入口");
            using(var changed=await Require(cq:25))changed.Forget();
            using(var changed=await Require(cq:25))check(!changed.TryReuse(adapted),"单个规格失效可重新编码");
            using(var last=await Require()){
                check(last.TryReuse(adapted),"其他规格不受影响");
                cache.Dispose();
                check(File.Exists(adapted)&&Readable(File.OpenRead(adapted)),"停机时在用入口在 FFmpeg 结束前仍有效");
            }
            check(!Directory.EnumerateFiles(dir.FullName,".xuji-tail-*.tmp").Any()&&!File.Exists(adapted)&&await Get()==null,
                "关闭后不再复用，自动清理所有私有片尾");
            if(encoder!=null)await Scheduled(encoder,dir.FullName,ct,check);
        }finally{
            SqliteConnection.ClearAllPools();
            RuntimePaths.TestDirectory=null;
            dir.Delete(true);
        }
    }

    static async Task Scheduled(string encoder,string dir,CancellationToken ct,Action<bool,string> check){
        var folders=new MediaFolders(Path.Combine(dir,"download"),Path.Combine(dir,"render"));
        MediaLibraryPaths.Commit(MediaLibraryPaths.ReadForEdit(),folders);
        var tail=Path.Combine(dir,"长版输入.mp4");
        string Input(int n)=>MediaLibraryPaths.EpisodePath(folders.Download,"演练",n);
        string Output(int n)=>MediaLibraryPaths.EpisodePath(folders.Output,"演练",n);
        var one=Input(1);
        Directory.CreateDirectory(Path.GetDirectoryName(one)!);
        async Task Clip(string file,int hz)=>await MediaEngine.Run(encoder,["-nostdin","-v","error","-n",
            "-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
            "-t","2","-c:v","libx264","-threads","2","-preset","ultrafast","-crf","26","-pix_fmt","yuv420p","-c:a","aac","-ac","2",file],ct);
        await Clip(one,400);
        await Clip(tail,680);
        var tailHash=MediaEngine.Hash(tail);
        File.Copy(one,Input(2));
        try{MediaEngine.ValidateOutput(one,tail,Output(1));throw new Exception("公开输出校验变宽");}
        catch(IOException){check(true,"公共导出仍拒绝在输入子目录生成成片");}
        var work=Path.Combine(folders.Output,".序集工作区");
        using(var session=new RunTailBuffer()){
            string? previous=null;
            for(int n=1;n<=2;n++){
                var meter=Stopwatch.StartNew();
                bool copied=false;
                var item=await LocalEpisodeRender.PrepareAsync(Input(n),Output(n),encoder,tail,
                    new Observe(()=>copied|=Directory.Exists(work)&&Directory.EnumerateFiles(work,"tail.mp4",SearchOption.AllDirectories).Any()),
                    ct,ct.ThrowIfCancellationRequested,session);
                Console.WriteLine($"真实短片 {n} {meter.Elapsed.TotalSeconds:F2}s {item.RouteDetail}");
                check(!copied&&item.TailHash==tailHash&&MediaEngine.Hash(tail)==tailHash,"上级目录片尾只读、未复制，输入指纹一致");
                check(item.Recipe==NvencPipeline.CopyRecipe&&item.Integrity==MediaEngine.DecodeProof&&
                      item.RouteDetail.Contains("复用本轮片尾")== (n==2),"每集整片验真，仅第二集复用已验证尾段");
                if(n==1)previous=item.OutputHash;
                else check(previous==item.OutputHash,"重复使用与首次输出逐字节一致");
            }
        }
        check(!Directory.EnumerateFiles(work,".xuji-tail-*.tmp",SearchOption.AllDirectories).Any(),"真实排片结束临时片尾完全移除");
    }

    sealed class Observe(Action action):IProgress<string>{
        public void Report(string text)=>action();
    }
}
