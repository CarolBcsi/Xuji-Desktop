using Xuji.Core;
using System.Diagnostics;
static class StartFenceTests {
    public static async Task Run(string temp,string worker,string ffmpeg,string sample,string tail,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"01-02 领单 "+name);
        var folder=Directory.CreateDirectory(Path.Combine(temp,"fence-"+Guid.NewGuid().ToString("N"))).FullName;
        var db=Path.Combine(folder,"db.sqlite");
        using var store=new Store(db);
        if(Store.InstalledVersion is {} release)store.ActivateRelease(release);
        var id=store.EnsureMediaFixture();store.SetPermission(id,"upload",true);
        store.StartDrill();
        var account="xuji-offline-media";
        string Pending(int ep){
            var key=store.BeginOfflineSubmission(account,id,1,ep,"lost",store.Control().Generation).Attempt;
            store.MarkSubmissionUnknown(key);return key;
        }
        string lost=Pending(3),missing=Pending(4);
        using var server=new Store(db+".simulated-platform.db");var ack=server.CreateFixtureReceipt(account,lost);
        var output=Path.Combine(folder,"valid.mp4");
        var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        long Enqueue()=>store.EnqueueRender(id,sample,tail,output,ffmpeg,probe);
        long render=Enqueue();
        Test(Enqueue()==render&&store.RenderJobs().Count==1,"同一有效任务重复排队只保留一份");
        store.Stop();
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(db);
        using var process=Process.Start(start)!;
        try{
            await RuntimePaths.Send(db,"status");
            using var second=Process.Start(start)!;
            Test(second.WaitForExit(6000)&&!process.HasExited,"同库双进程只有首个持有执行权");
            Test(store.Control().Intent=="stopped"&&!File.Exists(output),"打开软件并不执行旧任务");
            var g=store.Control().Generation;
            var command="run-queue:"+g;
            var first=await RuntimePaths.Send(db,command);
            var late=await RuntimePaths.Send(db,command);
            Test(first.Contains("启动")&&late.Contains("失效")&&store.Control().Generation==g+1,"双击开始只推进一代");
            var limit=DateTime.UtcNow.AddSeconds(32);
            while(!process.HasExited&&DateTime.UtcNow<limit&&store.RenderJobs().Single().State!="completed")await Task.Delay(200);
            var events=store.Events();
            Test(store.Submissions().Single(x=>x.Attempt==lost).Aid==ack.Aid&&store.Submissions().Count==2,"旧受理按原尝试精确找回");
            Test(store.RecoveryStatus(missing)?.Failures==1&&server.FindFixtureReceipt(account,missing)==null,"查无回执只延期不重投");
            var claim=events.Single(x=>x.Kind=="RENDER_CLAIMED").Id;
            Test(claim>events.Single(x=>x.Kind=="OFFLINE_SUBMISSION_ACCEPTED").Id&&
                claim>events.Single(x=>x.Kind=="OFFLINE_RECOVERY_DEFERRED").Id,"先核对两笔旧账再领取真实渲染");
            Test(store.RenderJobs().Single().State=="completed"&&File.Exists(output)&&events.Count(x=>x.Kind=="RENDER_COMPLETED")==1,"同任务实际出片一次");
            await RuntimePaths.Send(db,"stop");
            Test((await RuntimePaths.Send(db,command)).Contains("失效")&&store.Control().Intent=="stopped","迟到开始请求不复活旧代次");
        }finally{
            if(!process.HasExited){await RuntimePaths.Send(db,"shutdown");if(!process.WaitForExit(7000))throw new Exception("双启动测试退出超时");}
        }
    }
}