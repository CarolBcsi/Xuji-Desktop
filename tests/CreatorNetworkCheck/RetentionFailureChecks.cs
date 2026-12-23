using System.IO;
using System.Reflection;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task RetentionFailureChecks(){
        string? previous=RuntimePaths.TestDirectory;
        var failures=new List<Exception>();
        async Task Case(string label,Func<Task> run){
            RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-RetentionFailure-").FullName;
            try{await run();}
            catch(Exception error){failures.Add(new Exception(label,error));Console.Error.WriteLine($"FAIL {label}: {error.Message}");}
        }
        (CreatorWorkspace Pane,AutoQueuePanel Queue,NativeCreator Creator,DirectoryFixture Remote,CreatorDirectory Directory) Fixture(){
            using(var db=new Store(RuntimePaths.Database)){}
            var pane=new CreatorWorkspace();
            var queue=Read<AutoQueuePanel>(pane,"queue");
            var remote=new DirectoryFixture();
            var creator=new NativeCreator(remote,remote);
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow.AddMinutes(-2),[],[],1);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,directory);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Categories))!.SetValue(creator,new[]{new NativeCategory(27,"动画","综合动画")});
            Set(pane,"client",creator);
            Set(pane,"displayUid",99L);Set(pane,"displayDirectory",directory);
            // Avoid an unrelated asynchronous local audit during this deterministic failure test.
            Set(pane,"membershipAuditDirectory",directory);
            Set(queue,"uid",99L);Set(queue,"directory",directory);
            var ready=new CreatorQueueItem(8,"72","作品",8,"第8话","out.mp4","done","pending",false,false,false,false,null,true);
            var parked=ready with{Index=9,Episode=9,Title="第9话"};
            var pick=new CreatorPick(ready,"常规顺序",1,[]){Choices=[ready],ParkedChoices=[parked]};
            typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(queue,new NativeQueuePlan(null!,[],2,0,0,[]));
            typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!.Invoke(queue,[new CreatorQueueIndex([ready,parked]),pick]);
            typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!.Invoke(queue,[pick]);
            typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot",Flags)!.Invoke(queue,null);
            return (pane,queue,creator,remote,directory);
        }
        void Retained(AutoQueuePanel queue,CreatorDirectory directory,string label){
            var snapshot=queue.WorkflowSnapshot;
            Check(snapshot.Available&&snapshot.AccountUid==99&&snapshot.TotalCount==2&&snapshot.RemovedCount==1&&
                snapshot.DirectoryCapturedAt==directory.Captured&&!snapshot.AccountSynchronized,
                label+"保留完整计划、移出项和原目录时间");
            Check(snapshot.ExecutableCount==0&&snapshot.Items.All(x=>x.ExecutionSequence==null&&x.ControlKey==null&&!x.Enabled&&!x.Active)&&
                queue.Current==null&&queue.NextLocal==null&&queue.BatchChoices.Length==0,
                label+"清除执行、编辑和批量重用资格");
        }
        async Task Run(CreatorWorkspace pane,Func<CancellationToken,Task> job)=>
            await (Task)typeof(CreatorWorkspace).GetMethod("Run",Flags)!.Invoke(pane,[job])!;
        try{
            await Case("platform pause",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        await Run(f.Pane,_=>Task.FromException(NativeCreator.AutomationPause("fixture platform hold")));
                        Retained(f.Queue,f.Directory,"平台要求暂停后");
                        Check(CreatorProfile.Paused&&!Read<DispatcherTimer>(f.Pane,"timer").IsEnabled&&
                            Read<object?>(f.Pane,"slot")==null&&Read<object?>(f.Pane,"reconnectAt")==null,
                            "保留计划不解除平台暂停、不重启计时器或重连");
                        Check(f.Remote.Requests==0&&f.Remote.Writes==0,"平台暂停保留没有发起远端读写");
                        typeof(CreatorWorkspace).GetMethod("Logout",Flags)!.Invoke(f.Pane,["fixture logout"]);
                        Check(!f.Queue.WorkflowSnapshot.Available&&f.Queue.WorkflowSnapshot.TotalCount==0&&
                            f.Queue.WorkflowSnapshot.AccountUid==null,"暂停后原生登出仍清除旧账号计划");
                    }finally{f.Pane.EndSession();}
                }
            });
            await Case("pause with expired identity",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        var expired=(Exception)typeof(NativeCreator).GetMethod("Expired",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
                        var pause=NativeCreator.AutomationPause("fixture identity hold");
                        foreach(var key in pause.Data.Keys)expired.Data[key]=pause.Data[key];
                        await Run(f.Pane,_=>Task.FromException(expired));
                        Check(!f.Queue.WorkflowSnapshot.Available&&f.Queue.WorkflowSnapshot.TotalCount==0&&
                            f.Queue.WorkflowSnapshot.AccountUid==null&&Read<NativeCreator?>(f.Pane,"client")==null,
                            "平台暂停同时登录失效时仍执行登出，不保留旧账号计划");
                        Check(f.Remote.Requests==0&&f.Remote.Writes==0&&!Read<DispatcherTimer>(f.Pane,"timer").IsEnabled,
                            "登录失效清除计划不重连、不启动计时器且不请求平台");
                    }finally{f.Pane.EndSession();}
                }
            });
            await Case("journal failure",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        await Run(f.Pane,_=>{
                            using(var db=new Store(RuntimePaths.Database)){
                                var post=new NativePost(99,72,8,"第8话",new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
                                db.ClaimPost(post);db.AdvancePost(post,"提交待核");
                            }
                            using var sql=new SqliteConnection($"Data Source={RuntimePaths.Database}");sql.Open();
                            using var command=sql.CreateCommand();
                            command.CommandText="UPDATE native_posts SET updated='invalid-fixture-date'";
                            command.ExecuteNonQuery();
                            return Task.CompletedTask;
                        });
                        Retained(f.Queue,f.Directory,"本机回执读取失败后");
                        Check(Read<string>(f.Pane,"autoState")=="held"&&!Read<DispatcherTimer>(f.Pane,"timer").IsEnabled&&
                            Read<object?>(f.Pane,"reconnectAt")==null,"账本读取失败继续停止自动操作且不开定时重试");
                        using var sql=new SqliteConnection($"Data Source={RuntimePaths.Database}");sql.Open();
                        using var command=sql.CreateCommand();command.CommandText="SELECT stage FROM native_posts WHERE uid=99";
                        Check((string?)command.ExecuteScalar()=="提交待核"&&f.Remote.Requests==0,
                            "账本读取失败不释放最终提交待核占位且不请求平台");
                    }finally{f.Pane.EndSession();}
                }
            });
            await Case("batch cleanup",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        var input=new CreatorQueueItem(8,"72","作品",8,"第8话","out.mp4","done","pending",false,false,false,false,null,true);
                        input=input with{Fresh=new(RuntimePaths.Database,"fixture",8,1,1,1,new string('A',64),input,"简中")};
                        typeof(AutoQueuePanel).GetProperty("BatchChoices",Flags)!.SetValue(f.Queue,new[]{input});
                        Check((string?)typeof(CreatorWorkspace).GetMethod("BatchBlock",Flags)!.Invoke(f.Pane,null)=="",
                            "批量回归从已核对账号和可选本地成片入口开始");
                        await (Task)typeof(CreatorWorkspace).GetMethod("SubmitBatch",Flags)!.Invoke(f.Pane,
                            [new BatchPostRequest([input],BatchPostMode.Independent,1,null)])!;
                        Retained(f.Queue,f.Directory,"批量前置校验中断收尾后");
                        Check(ReferenceEquals(f.Creator.Directory,f.Directory)&&Read<object?>(f.Queue,"directory")==null&&
                            Read<object?>(f.Queue,"ranking")==null,"批量收尾不重新绑定投稿前旧目录或重新排片");
                        Check(f.Remote.Requests==0&&f.Remote.Writes==0,"批量失败收尾没有平台读写或重投");
                    }finally{f.Pane.EndSession();}
                }
            });
            await Case("batch cleanup with unreadable pending submission",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        var input=new CreatorQueueItem(8,"72","作品",8,"第8话","out.mp4","done","pending",false,false,false,false,null,true);
                        input=input with{Fresh=new(RuntimePaths.Database,"fixture",8,1,1,1,new string('A',64),input,"简中")};
                        typeof(AutoQueuePanel).GetProperty("BatchChoices",Flags)!.SetValue(f.Queue,new[]{input});
                        using(var db=new Store(RuntimePaths.Database)){
                            var post=new NativePost(99,72,8,"第8话",new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
                            db.ClaimPost(post);db.AdvancePost(post,"提交待核");
                        }
                        using(var sql=new SqliteConnection($"Data Source={RuntimePaths.Database}")){
                            sql.Open();using var command=sql.CreateCommand();
                            command.CommandText="UPDATE native_posts SET updated='invalid-fixture-date'";
                            command.ExecuteNonQuery();
                        }
                        await (Task)typeof(CreatorWorkspace).GetMethod("SubmitBatch",Flags)!.Invoke(f.Pane,
                            [new BatchPostRequest([input],BatchPostMode.Independent,1,null)])!;
                        Retained(f.Queue,f.Directory,"批量收尾遇到提交待核账本读取失败后");
                        Check(Read<object?>(f.Queue,"directory")==null&&Read<object?>(f.Queue,"ranking")==null&&
                            Read<string>(f.Pane,"autoState")=="held"&&!Read<DispatcherTimer>(f.Pane,"timer").IsEnabled,
                            "批量外层收尾不覆盖账本失败暂停或重新绑定旧目录");
                        using var sqlAfter=new SqliteConnection($"Data Source={RuntimePaths.Database}");sqlAfter.Open();
                        using var readStage=sqlAfter.CreateCommand();readStage.CommandText="SELECT stage FROM native_posts WHERE uid=99";
                        Check((string?)readStage.ExecuteScalar()=="提交待核"&&f.Remote.Requests==0&&f.Remote.Writes==0,
                            "批量嵌套失败保留最终提交占位且不发起平台重投");
                    }finally{f.Pane.EndSession();}
                }
            });
            await Case("different account directory",async()=>{
                var f=Fixture();
                using(f.Remote)using(f.Creator){
                    try{
                        f.Queue.BeginRecheck();
                        await f.Queue.UseDirectory(new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1),100);
                        Check(f.Queue.WorkflowSnapshot.AccountUid==100&&f.Queue.WorkflowSnapshot.TotalCount==0&&
                            f.Queue.WorkflowSnapshot.Items.Length==0,
                            "切换 UID 后的新目录清除旧账号保留计划");
                        Check(f.Remote.Requests==0&&f.Remote.Writes==0,"账号计划边界检查没有平台读写");
                    }finally{f.Pane.EndSession();}
                }
            });
        }finally{RuntimePaths.TestDirectory=previous;}
        if(failures.Count>0)throw new AggregateException("Retention failure path regression",failures);
    }
}
