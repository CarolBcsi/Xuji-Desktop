using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class ResolveBridgeTests {
    internal static async Task Run(string temp,string ffmpeg,string ffprobe,string sample,string ending,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-25.02 按需桥 "+name);
        static bool Refused(Action run){
            try{run();return false;}catch(InvalidOperationException){return true;}
        }
        var home=Directory.CreateDirectory(Path.Combine(temp,"resolve-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
        // Deliberately not .mp4: ffprobe recognizes the real content, but even
        // with the optional SDK installed a test cannot attach to a live editor.
        var clip=Path.Combine(source,"合成片.mov");
        File.Copy(sample,clip);
        var dest=Path.Combine(home,"render","output.mp4");
        var database=Path.Combine(home,"test.db");
        using var db=new Store(database);
        var show=db.EnsureMediaFixture();
        db.SetRenderPreferences(new(){Route=RenderRoute.Resolve});
        var id=db.EnqueueRender(show,clip,ending,dest,ffmpeg,ffprobe);
        Test(db.ResolveProjectName(id)==null&&Refused(()=>db.ArmResolveBridge(id,false)),"选择路线不等于授权，未确认无委托");
        var project=db.ArmResolveBridge(id,true);
        Test(project.StartsWith("XujiScratch_")&&db.ResolveProjectName(id)==project,"仅本次排队任务分配空白工程名");
        using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
        sql.Open();
        void Drift(string field){using var cmd=sql.CreateCommand();cmd.CommandText="UPDATE resolve_once SET "+field;cmd.ExecuteNonQuery();}
        Drift("born=born-1");
        Test(db.ResolveProjectName(id)==null,"进程重开即使 PID 相同也不可接管");
        db.ArmResolveBridge(id,true);
        Drift("armed=armed-1800");
        Test(db.ResolveProjectName(id)==null,"三十分钟授权失效");
        db.ArmResolveBridge(id,true);
        Drift("project='ordinary'");
        Test(db.ResolveProjectName(id)==null,"不得选择普通用户工程名");
        db.ArmResolveBridge(id,true);
        db.RevokeResolveBridge(id);
        Test(db.ResolveProjectName(id)==null,"明确撤销后清除");
        db.ArmResolveBridge(id,true);
        db.CancelRenderJob(id);db.RetryRenderJob(id);
        Test(db.ResolveProjectName(id)==null,"取消和重试不继承授权");
        db.ArmResolveBridge(id,true);
        db.StartDrill();
        Test(Refused(()=>db.ArmResolveBridge(id,true)),"运行时不得临时加授");
        db.Stop();
        Test(db.ResolveProjectName(id)==null,"停止并切换代次后旧授权失效");
        var permit=db.ArmResolveBridge(id,true);
        var snapshot=OfflineBackup.Create(database,Path.Combine(home,"backup"));
        Test(OfflineBackup.Verify(snapshot.Directory).Files.Length==1,"临时委托兼容快照完整性检查");
        db.StartDrill();
        var claimed=db.ClaimRender()!;
        Test(db.TakeResolveBridge(claimed with{Generation=claimed.Generation-1})==null,"拒绝旧代次冒领");
        var adapter=db.TakeResolveBridge(claimed);
        Test(adapter is ResolveBridge&&db.TakeResolveBridge(claimed)==null&&permit!=project,"同一任务仅可领取一次，重新授权更换空白工程");
        db.FinishRender(claimed,null,"isolated test");
        db.Stop();db.RetryRenderJob(id);
        var start=ResolveBridge.Command();
        Test(Path.IsPathFullyQualified(start.FileName)&&Path.GetFileName(start.FileName)=="ResolvePython.exe"&&
            start.ArgumentList.First()=="-I"&&!start.UseShellExecute&&start.RedirectStandardInput&&
            start.ArgumentList.All(x=>!x.Contains(clip)&&!x.Contains(permit)),"固定厂商解释器及内置命令，用户路径不作为代码");
        db.ArmResolveBridge(id,true);
        db.StartDrill();
        Test(await RenderQueueRunner.RunOne(database,default,db.Control().Generation),"授权任务执行完整持久队列");
        var job=db.RenderJobs().Single();
        var evidence=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence)!;
        Test(job.State=="completed"&&db.Events().Count(x=>x.Kind=="RESOLVE_ONCE_TAKEN")==2&&
            evidence.RouteDetail.Contains("失败")&&evidence.RouteDetail.Contains("回退")&&
            evidence.Recipe=="标准化软编"&&evidence.Media is {VideoCodec:"h264",PixelFormat:"yuv420p",AudioCodec:"aac"},
            "真实非 MP4 路径在启动桥前拦截，FFmpeg 产出 8 位 4:2:0 双轨");
        Test(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(dest)!).Single()==dest&&
            MediaEngine.Hash(dest)==evidence.OutputHash&&MediaEngine.Hash(clip)==MediaEngine.Hash(sample),
            "仅发布复验后的成片，未覆盖来源或残留临时件");
        db.Stop();
    }
}

