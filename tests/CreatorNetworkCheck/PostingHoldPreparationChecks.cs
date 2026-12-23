using System.IO;
using System.Net.Http;
using System.Reflection;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task PostingHoldPreparationChecks(MainWindow host){
        Check(!CreatorWorkspace.ShouldPrepareLocal(PriorityMode.Normal,"缺口","缺口",false),
            "没有投稿等待时同级缺口保持现有顺序，不抢占已就绪稿件");
        Check(CreatorWorkspace.ShouldPrepareLocal(PriorityMode.Normal,"新增","缺口",false),
            "没有投稿等待时更高优先级的本地任务仍先准备");
        Check(CreatorWorkspace.ShouldPrepareLocal(PriorityMode.Normal,"缺口","缺口",true),
            "投稿频率或额度等待时允许准备与当前同级的本地任务");
        string? previous=RuntimePaths.TestDirectory;
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-PostingHold-Preparation-").FullName;
        try{
            using var db=new Store(RuntimePaths.Database);
            var entry=new BangumiEntry(501,"频率等待测试","频率等待测试",1,2026);
            db.UpsertLibraryShow("frequencyhold","频率等待测试","频率等待测试",[],"71");
            db.SaveBangumiCalendar([entry]);
            db.BindBangumi("frequencyhold",501);
            foreach(string permission in new[]{"tracking","download","upload"})
                db.SetPermission("frequencyhold",permission,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();

            using var remote=new DirectoryFixture();
            using var creator=new NativeCreator(remote,remote);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
            await creator.Sync(null,default);
            await creator.LoadCategories(default);
            var permit=NativeAutoSlot.Arm(db,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,true);
            var panel=new CreatorWorkspace();
            Set(panel,"client",creator);
            panel.AttachFlow(host);
            Set(panel,"slot",permit);

            var queue=Read<AutoQueuePanel>(panel,"queue");
            queue.Scope=permit;
            var local=new LocalQueueEntry(new("frequencyhold",12,"episode-12.mp4",123,DateTime.UtcNow),501,1,71,
                "频率等待测试","episode-12-ready.mp4","第12话","缺口","简中");
            typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(queue,
                new NativeQueuePlan(null!,[local],1,0,0,[]));
            typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(queue,
                new CreatorQueueItem(0,"71","频率等待测试",9,"第9话","episode-9-ready.mp4",
                    "done","pending",false,false,false,false,null,true));
            typeof(AutoQueuePanel).GetProperty("CurrentKind",Flags)!.SetValue(queue,"缺口");
            Check(queue.NextLocal==local&&queue.Current!=null&&queue.CurrentKind=="缺口",
                "频率等待回归固定为当前已就绪缺口与同级本地缺口");

            using(var hold=new Store(RuntimePaths.Database))
                hold.StartSubmissionFrequencyHold(99,DateTimeOffset.UtcNow);
            int originReads=0;
            Set(panel,"readOrigin",(Func<int,CancellationToken,Task<JapanSeasonCandidate>>)((_,_)=>{
                originReads++;
                return Task.FromException<JapanSeasonCandidate>(
                    new IOException("isolated test network interruption",new HttpRequestException(HttpRequestError.NameResolutionError)));
            }));
            await (Task)typeof(CreatorWorkspace).GetMethod("TryAutoSubmit",Flags)!.Invoke(panel,[CancellationToken.None])!;

            Check(originReads==1,
                "投稿频率等待只阻止提交，同级缺口仍启动本地准备");
            Check(permit.Accepted==0&&db.NativePosts(99).Length==0&&remote.Writes==0,
                "同级缺口本地准备未领取投稿名额、写入账号稿件或发出平台写请求");
            panel.EndSession();
        }finally{RuntimePaths.TestDirectory=previous;}
    }
}
