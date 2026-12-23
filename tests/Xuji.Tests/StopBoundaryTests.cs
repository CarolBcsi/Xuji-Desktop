using Xuji.Core;

static class StopBoundaryTests {
    sealed class Late(string file,MemoryPlatform inner):IOfflinePlatform {
        public async Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token){
            var response=await inner.Submit(account,attempt,token);
            using var other=new Store(file);other.Stop();other.StartDrill();
            return response;
        }
        public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token)=>inner.Find(account,attempt,token);
    }
    public static async Task Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"01-04 停机 "+name);
        var path=Path.Combine(temp,Guid.NewGuid()+".db");
        using var s=new Store(path);
        s.UpsertLibraryShow("stop","停机测试","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission("stop",key,true);
        s.StartDrill();var old=s.Control().Generation;
        var platform=new MemoryPlatform();
        var flow=new OfflineSubmissionFlow(s,new Late(path,platform));
        using(var work=MediaWorkScope.Enter(path)){
            using var cts=MediaWorkScope.Link();
            CancellationTokenSource other;
            using(MediaWorkScope.Enter(path+".separate"))other=MediaWorkScope.Link();
            using(other){
                var result=await flow.Execute("offline","stop",1,1,"1",old);
                Test(result.State=="unknown"&&s.Events().Any(x=>x.Kind=="STOP_PENDING"),"提交临界区停机再开，迟到成功不可越代入账");
                Test(cts.IsCancellationRequested&&!other.IsCancellationRequested,"任务取消限定于当前资料库");
                using var nested=MediaWorkScope.Link();
                Test(nested.IsCancellationRequested,"旧异步上下文派生任务不能重启");
                s.DeferRecovery(result.Attempt,DateTimeOffset.UtcNow,"OLD",old);
                Test(s.RecoveryStatus(result.Attempt)==null,"旧回调不能延迟新一代回查");
                var recovered=await flow.Execute("offline","stop",1,1,"1",s.Control().Generation);
                Test(recovered.State=="accepted"&&recovered.Attempt==result.Attempt&&platform.SubmitCalls==1,"重启后只查不重投");
            }
        }
        using var fresh=MediaWorkScope.Enter(path);
        using var valid=MediaWorkScope.Link();
        Test(!valid.IsCancellationRequested,"显式重启的新工作可执行");
        platform.NextCode=-702;
        var refused=await flow.Execute("offline","stop",1,2,"2",s.Control().Generation);
        Test(refused.State=="unknown"&&s.QuotaFor("offline")==null,"旧限额回调不写入新代次");
        var active=s.Control().Generation;
        s.SeedDrill();
        Test(!s.Tick(old)&&!s.StartOffline(old,true)&&s.Control()==("simulation",active),"旧启动与旧调度请求失效");
        Test(!await s.PollInbox(default,old)&&!s.PollCatalog(default,old)&&!await s.ProcessIntake(default,old),"收件、监测与接收入口拒绝旧代次");
        await s.ProcessDelivery(platform,default,old);
        Test(!await RenderQueueRunner.RunOne(path,default,old)&&platform.SubmitCalls==2,"旧代次不接手新一轮渲染和交付");
        s.Stop();
        using var reopened=new Store(path);
        Test(reopened.Control()==("stopped",active+1)&&reopened.Jobs().All(x=>x.State=="paused")&&
            !reopened.RecoveryCandidates(DateTimeOffset.UtcNow).Any(),"重开保持暂停，未决待查但不领取");
    }
    public static async Task Media(string temp,string ffmpeg,Action<bool,string> check){
        string path=Path.Combine(temp,Guid.NewGuid()+".db");
        using var s=new Store(path);s.StartDrill();
        using(var scope=MediaWorkScope.Enter(path)){
            var task=MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-re","-f","lavfi","-i","testsrc2=size=160x90:rate=12","-t","20","-f","null","-"]);
            await Task.Delay(450);
            var live=!task.IsCompleted;
            s.Stop();bool stopped=false;
            try{await task.WaitAsync(TimeSpan.FromSeconds(6));}catch(OperationCanceledException){stopped=true;}
            check(live&&stopped,"01-04 停机 等待真实 FFmpeg 子进程中断回收");
            bool blocked=false;
            try{await MediaEngine.Run(Path.Combine(temp,"never.exe"),[]);}catch(OperationCanceledException){blocked=true;}
            check(blocked,"01-04 停机 阻止迟到探测拉起进程");
        }
        using var next=MediaWorkScope.Enter(path);
        check((await MediaEngine.Run(ffmpeg,["-version"])).Contains("ffmpeg version"),"01-04 停机 新手工核验不恢复后台");
    }
}
