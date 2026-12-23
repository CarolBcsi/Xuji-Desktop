using Microsoft.Data.Sqlite;
using Xuji.Core;

string encoder=Path.GetFullPath(args.Single());
if(!EnvironmentCheck.Pair(encoder))throw new ArgumentException("请指定本机 FFmpeg。");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timeout.Token;
var root=Path.Combine(@"E:\","Xuji-local-render-"+Guid.NewGuid().ToString("N"));
if(Path.Exists(root))throw new IOException("测试目录已存在。");
Directory.CreateDirectory(root);
RuntimePaths.TestDirectory=Path.Combine(root,"测试资料");
int count=0;
void Check(bool ok,string label){
    if(!ok)throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {++count} {label}");
}
async Task Reject(Func<Task> run,string label){
    try{await run();}
    catch(Exception e)when(e is InvalidDataException or IOException or InvalidOperationException){
        Check(true,label+" · "+e.Message);return;
    }
    throw new Exception("未拒绝 "+label);
}
async Task Clip(string path,int seconds,int pitch,string size="1920x1080"){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",$"testsrc2=size={size}:rate=24",
        "-f","lavfi","-i",$"sine=frequency={pitch}:sample_rate=48000","-t",seconds.ToString(),
        ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
}
static void ChangeLastByte(string path){
    var stamp=File.GetLastWriteTimeUtc(path);
    using(var stream=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
        stream.Position=stream.Length-1;
        var value=(byte)(stream.ReadByte()^1);
        stream.Position--;
        stream.WriteByte(value);
    }
    File.SetLastWriteTimeUtc(path,stamp);
}
try{
    MediaFolders paths=new(Path.Combine(root,"下载"),Path.Combine(root,"出片"));
    MediaLibraryPaths.Commit(MediaLibraryPaths.ReadForEdit(),paths);
    string work=Path.Combine(paths.Output,".序集工作区","本地排片");
    string Dest(int ep)=>MediaLibraryPaths.EpisodePath(paths.Output,"星港",ep);
    var source=Path.Combine(paths.Download,"星港原名","《星港原名》第001集.mp4");
    var tail=Path.Combine(root,"片尾","测试.mp4");
    var output=Dest(1);
    await Clip(source,4,420);
    await Clip(tail,2,660);
    Check(!LocalEpisodeRender.Occupied(source,output)&&!Directory.Exists(work),"无成片的目录检查不创建工作区");
    Task<RenderEvidence> Run(string src,string dest,IProgress<string>? progress=null,Action? guard=null,CancellationToken? token=null)=>
        LocalEpisodeRender.PrepareAsync(src,dest,encoder,tail,progress,token??ct,guard??(()=>{}));
    string low=Path.Combine(paths.Download,"《星港》第9集.mp4");
    await Clip(low,2,710,"1280x720");
    bool started=false;
    await Reject(()=>Run(low,Dest(9),new Reporter(s=>started|=s.Contains("NVENC"))),"720p 原片不得放大");
    Check(LocalProgrammeQuality.KnownLow(low)&&!started&&!File.Exists(Dest(9))&&!Directory.Exists(work),
        "拒绝前未启动出片、未生成凭据或临时文件");
    Check(!ProgrammeQuality.MeetsMinimum(1919,1080)&&!ProgrammeQuality.MeetsMinimum(1920,1079)&&
        !ProgrammeQuality.MeetsMinimum(1080,1920)&&ProgrammeQuality.MeetsMinimum(1920,1080)&&
        ProgrammeQuality.MeetsMinimum(3840,2160),"原片宽高分别核对，支持更高分辨率");
    await Reject(()=>Run(source,Dest(2)),"拦截跨集");
    await Reject(()=>Run(source,Path.Combine(root,"星港",Path.GetFileName(output))),"拦截出片目录外路径");
    await Reject(()=>Run(source,Path.Combine(paths.Output,"另一番",Path.GetFileName(output))),"拦截番名与目录不一致");
    await Reject(()=>Run(tail,output),"拦截下载目录外路径");
    var cancelled=new CancellationToken(true);
    try{await Run(source,output,token:cancelled);throw new Exception("取消被忽略");}
    catch(OperationCanceledException){Check(!File.Exists(output),"取消不出片");}
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllText(output,"已有文件");
    await Reject(()=>Run(source,output),"无凭据不覆盖");
    Check(File.ReadAllText(output)=="已有文件"&&LocalEpisodeRender.Read(source,output)==null,"保留未知成片");
    File.Delete(output);
    string collision=Path.Combine(Path.GetDirectoryName(output)!,"《星港》第01集.mkv");
    File.WriteAllText(collision,"用户文件");
    Check(LocalEpisodeRender.Occupied(source,output),"排片前识别同集不同补零的 MKV");
    await Reject(()=>Run(source,output),"同集 MKV 冲突");
    Check(File.ReadAllText(collision)=="用户文件"&&!File.Exists(output),"不重复出片");
    File.Delete(collision);
    bool block=false;
    await Reject(()=>Run(source,output,new Reporter(s=>block=s.Contains("NVENC")),()=>{
        if(block)throw new InvalidOperationException("排片已撤销");
    }),"运行中重新检查授权");
    Check(block&&!File.Exists(output),"guard 撤销无成片");
    Task? reentry=null;
    var result=await Run(source,output,new Reporter(s=>{
        Console.WriteLine(s);
        if(s.Contains("NVENC"))reentry??=Reject(()=>Run(source,output),"拦截同集重入");
    }));
    await (reentry??throw new Exception("缺少显卡编码进度"));
    Console.WriteLine(result.RouteDetail);
    Check(result.Media is {Width:1920,Height:1080},"1080p 原片实际输出 1920×1080");
    Check(result is {Route:RenderRoute.Nvenc,Integrity:MediaEngine.DecodeProof}&&result.RouteDetail.Contains("NVENC")&&
        Math.Abs(result.Media.Duration-6)<.15&&result.Output==output,"NVENC 出片并双轨解码验片");
    Check(result.SourceHash==MediaEngine.Hash(source)&&result.OutputHash==MediaEngine.Hash(output)&&
        result.TailHash==MediaEngine.Hash(tail),"成片、原片、尾段与凭据一致");
    using(var db=new Store(RuntimePaths.Database)){
        var seconds=await db.CoverProgrammeAsync(encoder,output,result.OutputHash,ct);
        Check(seconds is >3.95 and <4.05,"封面边界只包含正片");
    }
    Check(LocalEpisodeRender.Read(source,output)?.OutputHash==result.OutputHash,"重读凭据");
    using(var migrated=new Store(Path.Combine(root,"独立目录.db"))){
        var recovered=await migrated.CoverProgrammeAsync(encoder,output,result.OutputHash,ct,source);
        Check(recovered is >3.95 and <4.05,"缺少封面记录时从有效本地回执恢复正片范围");
        Check(await migrated.CoverProgrammeAsync(encoder,output,result.SourceHash,ct,source)==null,"不能借用其他成片的回执");
    }
    var originalTime=File.GetLastWriteTimeUtc(output);
    Check((await Run(source,output)).OutputHash==result.OutputHash&&File.GetLastWriteTimeUtc(output)==originalTime,
        "复用已核对成片，不重编码");
    var receipt=Directory.GetFiles(work,"*.json",SearchOption.AllDirectories).Single();
    var displaced=Path.Combine(root,"临时移走.mp4");
    File.Move(output,displaced);
    Check(LocalEpisodeRender.Occupied(source,output)&&LocalEpisodeRender.Read(source,output)==null,"孤立凭据暂停排片");
    File.Move(displaced,output);
    var bytes=File.ReadAllBytes(receipt);
    File.WriteAllText(receipt,"{}");
    Check(LocalEpisodeRender.Read(source,output)==null,"损坏凭据不认领");
    await Reject(()=>Run(source,output),"损坏凭据不自动修补");
    Check(File.ReadAllText(receipt)=="{}"&&MediaEngine.Hash(output)==result.OutputHash,"保留损坏凭据和成片");
    File.WriteAllBytes(receipt,bytes);
    foreach(var path in new[]{source,output}){
        ChangeLastByte(path);
        var changed=MediaEngine.Hash(path);
        Check(LocalEpisodeRender.Read(source,output)?.OutputHash==result.OutputHash,"轻量刷新不重算媒体指纹");
        await Reject(()=>Run(source,output),"同长度、同时间的内容变更拒绝复用");
        Check(MediaEngine.Hash(path)==changed,"保留变更文件");
        ChangeLastByte(path);
    }
    File.SetLastWriteTimeUtc(output,originalTime.AddSeconds(-2));
    Check(LocalEpisodeRender.Read(source,output)==null,"成片时间变化后不认领");
    await Reject(()=>Run(source,output),"变更后成片不覆盖");
    File.SetLastWriteTimeUtc(output,originalTime);
    File.SetLastWriteTimeUtc(source,File.GetLastWriteTimeUtc(source).AddSeconds(-2));
    Check(LocalEpisodeRender.Read(source,output)==null,"原片时间变化后不认领");
    Check(MediaEngine.Hash(output)==result.OutputHash,"变更后仍保留成片");
    var mkv=Path.Combine(paths.Download,"《星港》第02集.mkv");
    await Clip(mkv,3,500,"2560x1440");
    File.Move(tail,Path.Combine(root,"快速上传.mp4"));
    tail=Path.Combine(root,"快速上传.mp4");
    await Reject(()=>LocalEpisodeRender.PrepareAsync(mkv,Dest(2),encoder,"",null,ct,()=>{}),
        "空配置仅允许已核验的默认片尾，不自动采用同名测试文件");
    using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct)){
        try{
            await Run(mkv,Dest(2),new Reporter(s=>{if(s.Contains("验片通过"))cancel.Cancel();}),token:cancel.Token);
            throw new Exception("忽略发布前取消");
        }catch(OperationCanceledException){
            Check(cancel.IsCancellationRequested&&!File.Exists(Dest(2))&&
                Directory.GetFiles(work,"*",SearchOption.AllDirectories).SequenceEqual([receipt]),
                "验片后取消不发布，清理本轮临时文件");
        }
    }
    var full=await Run(mkv,Dest(2));
    Check(full.Recipe==NvencPipeline.Recipe&&full.Route==RenderRoute.Nvenc&&Math.Abs(full.Media.Duration-5)<.15&&
        full.Media is {Width:2560,Height:1440},
        "平铺 MKV 与上级目录的指定片尾走全片 NVENC");
    Check(Directory.GetFiles(work,"*",SearchOption.AllDirectories) is {Length:2} receipts&&
        receipts.All(f=>Path.GetExtension(f)==".json"&&new FileInfo(f).Length<16384)&&
        Directory.GetFiles(paths.Output,"*.mp4",SearchOption.AllDirectories).Length==2,"每集只留一个成片和小凭据");
}finally{
    SqliteConnection.ClearAllPools();
    RuntimePaths.TestDirectory=null;
    MediaEngine.RejectLinks(root);
    if(Path.GetDirectoryName(root)==@"E:\"&&Path.GetFileName(root).StartsWith("Xuji-local-render-",StringComparison.Ordinal)){
        foreach(var name in new[]{@"下载\星港原名\《星港原名》第001集.mp4",@"下载\《星港》第9集.mp4",@"下载\《星港》第02集.mkv",
            @"片尾\测试.mp4","快速上传.mp4","临时移走.mp4",@"出片\星港\《星港》第1集.mp4",@"出片\星港\《星港》第2集.mp4"}){
            var file=Path.Combine(root,name);
            MediaEngine.RejectLinks(file);
            if(File.Exists(file))File.Delete(file);
        }
    }
}

sealed class Reporter(Action<string> report):IProgress<string>{
    public void Report(string value)=>report(value);
}
