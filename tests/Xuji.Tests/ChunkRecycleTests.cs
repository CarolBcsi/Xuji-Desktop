using Microsoft.Data.Sqlite;
using Xuji.Core;
public static class ChunkRecycleTests {
    public static async Task Run(string temp,string ffmpeg,string ffprobe,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"xuji-chunks-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(home,"offline.db");
        using var s=new Store(file);
        void Test(bool ok,string msg)=>check(ok,"08-46.02 "+msg);
        var raw=Directory.CreateDirectory(Path.Combine(home,"raw")).FullName;
        var main=Path.Combine(raw,"source.mp4");var tail=Path.Combine(raw,"tail.mp4");
        async Task Clip(string target,string video,string duration)=>await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",video,
            "-f","lavfi","-i","sine=frequency=330:sample_rate=48000","-t",duration,"-c:v","libx264","-preset","ultrafast","-crf","5","-pix_fmt","yuv420p","-c:a","aac",target]);
        await Clip(main,"testsrc2=size=1920x1080:rate=25","3");
        await Clip(tail,"smptebars=size=1920x1080:rate=24","1");
        var hash=MediaEngine.Hash(main);var tailHash=MediaEngine.Hash(tail);
        Test(new FileInfo(main).Length>1048576&&(await new MediaEngine(ffmpeg,ffprobe).Probe(main)).Audio,"生成实际多分片音视频");
        const string show="Chunks38";
        var now=DateTimeOffset.UtcNow.AddMinutes(-4);
        var detail=new SiteDetail(show,"片段",2,"日本",2,"ok",Enumerable.Range(1,9).ToArray(),[1],[2],[3],[4]);
        s.RecordScan(new("local","main",now,[1,2,3,4,5,6,7],[detail]),now);
        s.ConfirmDiscovery("local",show,2,now);s.ConfigureEncoder(ffmpeg);
        s.SetPermission(show,"tracking",true);s.SetPermission(show,"download",true);s.StartDrill();
        var gaps=s.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(x=>x.Episode);
        long Add(int n)=>s.AddIntake(gaps[n],main,tail,false);
        void Sql(string path,string statement){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            db.Open();using var q=db.CreateCommand();q.CommandText=statement;q.ExecuteNonQuery();
        }
        var first=Add(5);
        Test(await s.ProcessIntake(default)&&!s.ChunkSettings().Enabled&&s.ChunkEntries().Count==0,"默认关闭，普通接收不创建分片");
        s.ConfigureChunkPlan(true,1);
        var second=Add(6);
        var gen=s.Control().Generation;
        Test(!await s.ProcessIntake(default,gen-1)&&s.ChunkEntries().Count==0,"旧代次不能领取或创建分片");
        var local=s.Intakes().Single(x=>x.Id==second).Local;
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllBytes(local+".part",File.ReadAllBytes(main)[..31337]);
        Test(await s.ProcessIntake(default,gen)&&s.Intakes().Any(x=>x.Id==second&&x.State=="ready"&&x.Resumed==31337),"非整块断点逐字节复核并接收");
        if(s.ChunkEntries().Count==0)throw new Exception(s.Intakes().Last().Error);
        ChunkEntry Row()=>s.ChunkEntries().Single(x=>x.Intake==second);
        var staged=Row();
        long before=new FileInfo(staged.Path).Length;
        Test(staged.Result=="待回收"&&staged.Complete>0&&before>staged.Bytes&&MediaEngine.Hash(local)==hash,"分片实体落盘，完整指纹与受管副本一致");
        var due=DateTimeOffset.FromUnixTimeMilliseconds(s.ChunkSettings().Due);
        Test(!s.RecycleChunks(due.AddMilliseconds(-1),default)&&Row().Released==0,"周期未到不计量");
        Test(!s.RecycleChunks(due,new CancellationToken(true))&&s.ChunkSettings().Rounds==0,"取消不推进交接轮次");
        Test(!s.RecycleChunks(due,default,gen-1),"旧代次清扫回调被拒绝");
        var lease=s.TryAcquireLease("intake:"+second,"other",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(2))!;
        Test(s.RecycleChunks(due,default)&&Row().Result=="保留"&&Row().Released==0,"活动租约保护分片");
        s.ReleaseLease(lease);
        Test(!s.RecycleChunks(due,default)&&s.ChunkSettings().Rounds==1,"同一周期不重复回收");
        s.Stop();
        Test(!s.RecycleChunks(due.AddMinutes(1),default)&&Row().Released==0,"全局停机不执行到期计划");
        s.StartDrill();
        using(var reopened=new Store(file)){
            Test(reopened.ChunkSettings().Enabled&&reopened.ChunkSettings().Rounds==1,"进程重开保留计划进度");
            Test(!reopened.RecycleChunks(due.AddMinutes(1),default,gen),"停机前回调不得跨代");
            Test(reopened.RecycleChunks(due.AddMinutes(1),default)&&Row().Result=="已回收","解除引用后下一轮回收");
        }
        var saved=Row().Released;var after=new FileInfo(staged.Path).Length;
        Test(saved==before-after&&saved>0&&after>0,"按缓存实际分配减少记账，保留登记头");
        Test(s.RecycleChunks(due.AddMinutes(2),default)&&Row().Released==saved&&s.Events().Count(x=>x.Kind=="CHUNK_RELEASE")==1,"后续空轮不重复记释放量");
        var third=Add(7);
        Test(await s.ProcessIntake(default)&&s.Intakes().Single(x=>x.Id==third).State=="ready","新的接收拥有独立缓存");
        ChunkEntry Third()=>s.ChunkEntries().Single(x=>x.Intake==third);
        var originalSize=new FileInfo(Third().Path).Length;
        var thirdEntry=Third();
        Sql(file,$"UPDATE intake_cache SET token='../untrusted' WHERE job={third}");
        Test(s.RecycleChunks(due.AddMinutes(3),default)&&Third().Path==""&&Third().Result=="未知"&&new FileInfo(thirdEntry.Path).Length==originalSize,
            "登记目录标识异常不跟随、不阻断下一轮");
        Sql(file,$"UPDATE intake_cache SET token='{thirdEntry.Token}' WHERE job={third};UPDATE leases SET owner='' WHERE resource='intake:{third}'");
        Test(s.RecycleChunks(due.AddMinutes(4),default)&&Third().Result=="保留"&&Third().Released==0,"异常租约不能推断为无引用");
        Sql(file,$"UPDATE leases SET owner='fixture' WHERE resource='intake:{third}'");
        Sql(Third().Path,"UPDATE packets SET digest='invalid' WHERE pos=0");
        Test(s.RecycleChunks(due.AddMinutes(5),default)&&Third().Result=="保留"&&Third().Released==0&&new FileInfo(Third().Path).Length==originalSize,"分片指纹损坏保留整库");
        s.ConfigureChunkPlan(false);
        Test(!s.RecycleChunks(due.AddDays(1),default),"取消计划不复活");
        var fourth=Add(8);
        Test(await s.ProcessIntake(default)&&!s.ChunkEntries().Any(x=>x.Intake==fourth),"取消后不再创建新分片");
        Test(MediaEngine.Hash(main)==hash&&MediaEngine.Hash(tail)==tailHash&&MediaEngine.Hash(local)==hash,"原件、尾段和受管副本均未改写");
        Test(!File.Exists(file+".simulated-platform.db")&&s.Submissions().Count==0,"不触碰模拟上传哈希或任何真实业务");
        s.Stop();
    }
}
