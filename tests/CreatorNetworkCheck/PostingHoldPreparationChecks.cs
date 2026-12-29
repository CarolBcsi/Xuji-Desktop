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
        var priorHost=host.SourceHost.Content;
        using var cycle=new CancellationTokenSource();
        using var accepting=new CancellationTokenSource();
        var sources=new SourceWorkspace();
        var monitor=Read<BangumiWatchPanel>(sources,"watch");
        try{
            using var db=new Store(RuntimePaths.Database);
            // Exercise the parallel renderer with the same active-preparation
            // gates as the installed desktop. The mocked lookup below fails
            // before any tool could be run, and no watcher timer is started.
            var encoder=Path.Combine(RuntimePaths.TestDirectory,"ffmpeg.exe");
            File.WriteAllBytes(encoder,[]);
            File.WriteAllBytes(Path.Combine(RuntimePaths.TestDirectory,"ffprobe.exe"),[]);
            db.ConfigureEncoder(encoder);
            Set(monitor,"joined",true);
            Set(monitor,"cycle",cycle);
            Set(monitor,"accepting",accepting);
            host.SourceHost.Content=sources;
            Check(host.PreparingFlow,"准备通道已启动，隔离测试不会发起真实下载");
            var entry=new BangumiEntry(501,"频率等待测试","频率等待测试",1,2026);
            db.UpsertLibraryShow("frequencyhold","频率等待测试","频率等待测试",[],"71");
            db.UpsertLibraryShow("longhold","长片测试","长片测试",[],"72");
            db.UpsertLibraryShow("splithold","分段测试","分段测试",[],"73");
            db.SaveBangumiCalendar([entry,new BangumiEntry(502,"长片测试","长片测试",1,2026),
                new BangumiEntry(503,"分段测试","分段测试",1,2026)]);
            db.BindBangumi("frequencyhold",501);
            db.BindBangumi("longhold",502);
            db.BindBangumi("splithold",503);
            foreach(string permission in new[]{"tracking","download","upload"}){
                db.SetPermission("frequencyhold",permission,true);
                db.SetPermission("longhold",permission,true);
                db.SetPermission("splithold",permission,true);
            }
            typeof(Store).GetMethod("SaveSeriesSplit",Flags)!.Invoke(db,[99L,73L,"splithold",503,EpisodeSplit.DefaultSeries]);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();

            using var remote=new DirectoryFixture();
            using var creator=new NativeCreator(remote,remote);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
            await creator.Sync(null,default);
            await creator.LoadCategories(default);
            var permit=NativeAutoSlot.Arm(db,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,true);
            var panel=new CreatorWorkspace();
            // The isolated host is an uninitialized shell. Use the real WPF control.
            var dispatcher=panel.Dispatcher;
            int checkedOnUi=0;
            await Task.Run(()=>CreatorWorkspace.CheckEditUi(dispatcher,()=>{
                dispatcher.VerifyAccess();
                checkedOnUi++;
            },CancellationToken.None));
            using(var cancelled=new CancellationTokenSource()){
                cancelled.Cancel();
                try{
                    await Task.Run(()=>CreatorWorkspace.CheckEditUi(dispatcher,()=>checkedOnUi++,cancelled.Token));
                    throw new Exception("取消后仍执行界面复核");
                }catch(OperationCanceledException){}
            }
            Check(checkedOnUi==1,"后台多 P 的编辑授权回到界面线程核对，取消后不得继续");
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
            var extension=new LocalQueueEntry(new("longhold",13,"episode-13.mp4",123,DateTime.UtcNow),502,1,72,
                "长片测试","episode-13-ready.mp4","第13话","补档","繁中"){
                Traffic=new HistoricalTrafficProof(99,17,11,27,600,new string('A',64))};
            var row=new NativeReview(99,71,3,31,"BV0000000031","第3话",0,true,NativeReview.Repair,"");
            var split=new LocalQueueEntry(new("splithold",14,"episode-14.mp4",123,DateTime.UtcNow),503,1,73,
                "分段测试","episode-14-ready.mp4","第14话","新增","简中");
            await ParallelRenderSeatChecks(row,local,extension,split,db.SeriesSplitSettings(99).Single());
            Check(!CreatorWorkspace.ExtendedPreparation(row)&&!CreatorWorkspace.ExtendedPreparation(extension with{Traffic=null})&&
                CreatorWorkspace.ExtendedPreparation(row with{Action=NativeReview.First})&&
                CreatorWorkspace.ExtendedPreparation(row with{Action=NativeReview.Second})&&CreatorWorkspace.ExtendedPreparation(extension),
                "历史短版、基础补档与历史加长、两档修订分开准备");
            var a=new CreatorWorkspace.RenderTarget(71,12,"episode-12.mp4","episode-12-ready.mp4");
            var b=new CreatorWorkspace.RenderTarget(72,13,"episode-13.mp4","episode-13-ready.mp4");
            Check(a.Conflicts(b with{Collection=71,Episode=12})&&a.Conflicts(b with{Output="./EPISODE-12-READY.MP4"})&&
                a.Conflicts(b with{Source=a.Output})&&a.Conflicts(b with{Output=a.Source})&&!a.Conflicts(b),
                "同集、大小写别名和输入输出交叉冲突互斥");
            Check(CreatorWorkspace.CanPrepareBeside(a,b,false,false)&&!CreatorWorkspace.CanPrepareBeside(a,b,true,false)&&
                !CreatorWorkspace.CanPrepareBeside(a,b,false,true)&&!CreatorWorkspace.CanPrepareBeside(a,null,true,true)&&
                !CreatorWorkspace.CanPrepareBeside(a,a,false,false),"Worker、分 P 和后台出片共享两个准备位置");
            var head=queue.Current!;
            var listed=head with{Index=17,Episode=12,File="split-origin.mp4"};
            var series=new AutoQueuePanel.SeriesQueue();
            series.Add(new(99,71,Guid.NewGuid(),EpisodeSplit.DefaultSeries,listed),false);
            var pick=new CreatorPick(listed,"原顺序",2,new()){Choices=[listed,head]};
            var nextReady=series.Executable(pick);
            var both=new AutoQueuePanel.SeriesQueue();
            both.Add(new(99,71,Guid.NewGuid(),EpisodeSplit.DefaultSeries,listed),true);
            var ordinary=AutoQueuePanel.ForegroundPick(both,both.Executable(pick),permit);
            Check(ReferenceEquals(ordinary.Next,head)&&ordinary.Eligible==2&&
                ordinary.Choices.SequenceEqual([listed,head])&&both.Request(listed)!=null&&
                AutoQueuePanel.ForegroundPick(both,both.Executable(pick with{Choices=[listed],Eligible=1}),permit).Next==listed,
                "已预制分 P 可独立领取，前台仍选已就绪普通稿，不改列表顺序，单独有分 P 时也能选中");
            Check(ReferenceEquals(nextReady.Next,head)&&nextReady.Eligible==1&&nextReady.Choices.SequenceEqual([head])&&
                pick.Choices.SequenceEqual([listed,head])&&series.Executable(pick with{Choices=[listed]}).Next==null,
                "待分 P 保留编辑顺序，不阻塞现有成片，单独一集等待预制时不领取");
            series.Add(new(99,71,Guid.NewGuid(),EpisodeSplit.DefaultSeries,head),true);
            var moved=pick with{Next=head,Choices=[head,listed]};
            series.PlanResume(moved,_=>"old");
            Check(!series.PrioritizeResume&&series.Executable(moved).Next==head,
                "已预制稿手排在先时，其他集不能抢位");
            series.PlanResume(pick,x=>x.Item==listed?"old":null);
            Check(series.PrioritizeResume&&series.Executable(pick).Next==null,
                "限频中原顺序靠前且有已合并回执的分 P 可优先复核");
            series.ApplyResume(permit);
            Check(!series.PrioritizeResume&&series.Executable(pick).Next==head,
                "缓存已被领取或失效，不撤掉原排片");
            SeriesResumeQueueChecks(head,listed);
            PriorityLaneChecks(permit,head,listed,local,extension);
            MultipartConcurrencyChecks(permit,head,creator);
            Check(CreatorWorkspace.UploadingEpisode(head with{PartOrigins=[head with{Episode=12}]},71,12)&&
                !CreatorWorkspace.UploadingEpisode(head,72,9),"传输中的分 P 每集均保留，不误拦其他合集");
            typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(queue,
                new NativeQueuePlan(null!,[local,extension],2,0,0,[]));

            using(var hold=new Store(RuntimePaths.Database))
                hold.StartSubmissionFrequencyHold(99,DateTimeOffset.UtcNow);
            int originReads=0;
            var shortStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var longStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var splitStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Set(panel,"readOrigin",(Func<int,CancellationToken,Task<JapanSeasonCandidate>>)(async (id,token)=>{
                Interlocked.Increment(ref originReads);
                (id==501?shortStarted:id==502?longStarted:splitStarted).TrySetResult();
                if(id==501)await release.Task.WaitAsync(token);
                else await Task.Delay(Timeout.Infinite,token);
                throw new IOException("isolated test network interruption",new HttpRequestException(HttpRequestError.NameResolutionError));
            }));
            await (Task)typeof(CreatorWorkspace).GetMethod("TryAutoSubmit",Flags)!.Invoke(panel,[CancellationToken.None])!;
            await Task.WhenAll(shortStarted.Task,longStarted.Task).WaitAsync(TimeSpan.FromSeconds(8));
            typeof(CreatorWorkspace).GetMethod("BeginParallelReview",Flags)!.Invoke(panel,[permit,creator.Account,head]);
            var parallelLabel=(string)typeof(CreatorWorkspace).GetProperty("concurrentStatus",Flags)!.GetValue(panel)!;
            const string matching="正在匹配下一集的原片、回执与成片。";
            Check(parallelLabel.Length>0&&parallelLabel.IndexOf(matching,StringComparison.Ordinal)==
                parallelLabel.LastIndexOf(matching,StringComparison.Ordinal),"多个准备任务匹配中只显示一次相同状态");
            release.SetResult();
            var due=DateTime.UtcNow.AddSeconds(8);
            while(permit.OriginHold(501,DateTimeOffset.UtcNow)==null&&DateTime.UtcNow<due)await Task.Delay(15);
            Check(Volatile.Read(ref originReads)==2&&permit.OriginHold(501,DateTimeOffset.UtcNow)!=null&&
                Read<CancellationTokenSource?>(panel,"concurrentRender")!=null,
                "限频中两路同时准备，重复唤醒不重入，短片读取中断不取消长片");
            typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(queue,
                new NativeQueuePlan(null!,[local,extension,split],3,0,0,[]));
            due=DateTime.UtcNow.AddSeconds(8);
            while(!splitStarted.Task.IsCompleted&&DateTime.UtcNow<due){
                typeof(CreatorWorkspace).GetMethod("BeginParallelReview",Flags)!.Invoke(panel,[permit,creator.Account,head]);
                await Task.Delay(40);
            }
            Check(splitStarted.Task.IsCompleted&&Volatile.Read(ref originReads)==3&&
                Read<CancellationTokenSource?>(panel,"concurrentRender")!=null,
                "长修订未完成时分 P 名单中的本地原片立即补位，频率等待不阻断准备");
            panel.EndSession();
            due=DateTime.UtcNow.AddSeconds(8);
            while(Read<CancellationTokenSource?>(panel,"concurrentRender")!=null&&DateTime.UtcNow<due)
                await Task.Delay(15);
            Check(Read<CancellationTokenSource?>(panel,"concurrentRender")==null&&Volatile.Read(ref originReads)==3,
                "退出后释放所有准备位置，不再继续排片");
            Check(permit.Accepted==0&&db.NativePosts(99).Length==0&&remote.Writes==0,
                "同级缺口本地准备未领取投稿名额、写入账号稿件或发出平台写请求");
        }finally{
            cycle.Cancel();
            accepting.Cancel();
            Set(monitor,"joined",false);
            Set(monitor,"cycle",null);
            Set(monitor,"accepting",null);
            host.SourceHost.Content=priorHost;
            RuntimePaths.TestDirectory=previous;
        }
    }
}
