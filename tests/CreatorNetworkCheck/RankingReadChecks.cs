using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task RankingReadChecks(){
        var home=RuntimePaths.TestDirectory??throw new InvalidOperationException();
        using var db=new Store(RuntimePaths.Database);
        var entry=new BangumiEntry(401,"星港","星港",1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        using var service=new DirectoryFixture();
        using var creator=new NativeCreator(service,service);
        var identity=typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!;
        var user=new NativeIdentity(99,"offline");
        identity.SetValue(creator,user);
        await creator.Sync(null,default);
        await creator.LoadCategories(default);
        var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var board=new SourceWorkspace();
        Set(host,"SourceHost",new ContentControl{Content=board});
        using var receive=new CancellationTokenSource();
        using var cycle=new CancellationTokenSource();
        var watch=Read<object>(board,"watch");
        Set(watch,"accepting",receive);Set(watch,"cycle",cycle);Set(watch,"joined",true);
        var panel=new CreatorWorkspace();
        Set(panel,"client",creator);
        panel.AttachFlow(host);
        var permit=NativeAutoSlot.Arm(db,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,true);
        Set(panel,"slot",permit);
        var queue=Read<AutoQueuePanel>(panel,"queue");
        var timer=Read<DispatcherTimer>(panel,"localScan");
        string State()=>Read<string>(panel,"autoState");
        string Hint()=>Read<TextBlock>(panel,"automaticHint").Text;
        Task Tick(bool force=false)=>(Task)typeof(CreatorWorkspace).GetMethod("CheckLocal",Flags)!.Invoke(panel,[true,force])!;
        var config=Path.Combine(RuntimePaths.Data,"media-folders.json");
        var folders=new MediaFolders(Path.Combine(home,"下载"),Path.Combine(home,"出片"));
        File.WriteAllText(config,JsonSerializer.Serialize(folders));
        FileStream Block()=>File.Open(config,FileMode.Open,FileAccess.Read,FileShare.None);
        DateTimeOffset? Due()=>Read<DateTimeOffset?>(panel,"retryRankingAt");
        void Elapse()=>Set(panel,"retryRankingAt",DateTimeOffset.UtcNow.AddSeconds(-1));
        try{
            timer.Start();
            await Tick();
            Check(panel.ContinuousRunning&&State()=="waiting"&&!queue.RankingFailed&&service.Writes==0,
                "本地排片基线有效，隔离账号无投稿操作 "+State()+" "+Hint());
            using(Block()){
                await Tick();
                Check(panel.ContinuousRunning&&State()=="waiting"&&ReferenceEquals(permit,Read<NativeAutoSlot>(panel,"slot"))&&
                    timer.IsEnabled&&queue.RankingFailed&&queue.Current==null&&queue.NextLocal==null,
                    "配置被占用只撤销执行资格，保留原授权与时钟 "+State()+" "+Hint());
                var due=Due();
                Check(due>DateTimeOffset.UtcNow&&Hint().Contains("排片")&&Read<DateTimeOffset?>(panel,"retryDirectoryAt")==null&&
                    queue.WorkflowSnapshot.ExecutableCount==0&&queue.WorkflowSnapshot.Items.All(x=>x.ControlKey==null),
                    "本地排片冲突单独定时，旧顺位和编辑键不能执行");
                var gate=panel.CaptureWorkflowRuntime().Gate;
                Check(gate is {State:"localReadWait",SubmissionBlocked:true,Armed:true}&&gate.NextCheckAt==due&&
                    gate.Reason.Contains("排片")&&!gate.Reason.Contains(home),"监控可区分本地排片等待与平台限制，未暴露路径");
                int reads=service.Requests;
                Set(panel,"renderReady",true);
                await Tick(true);
                Check(Due()==due&&service.Requests==reads&&service.Writes==0,
                    "出片提示与提前扫描均不缩短本地等待，不转入平台重连");
                Set(panel,"renderReady",false);
                var receiptDue=DateTimeOffset.UtcNow.AddMinutes(5);
                Set(panel,"nextAfterReceipt",receiptDue);
                Elapse();await Tick(true);
                Check(Due()<DateTimeOffset.UtcNow&&panel.CaptureWorkflowRuntime().Gate.NextCheckAt==receiptDue&&
                    service.Requests==reads,"短读等待不能提前越过已排定的回执复查时间");
                Set(panel,"nextAfterReceipt",null);
                await Tick();
                Check(panel.ContinuousRunning&&Due()>due&&queue.RankingFailed,"持续占用按次数延长重查，不忙轮询");
            }
            Elapse();
            await Tick();
            Check(panel.ContinuousRunning&&State()=="waiting"&&Due()==null&&!queue.RankingFailed&&
                permit.SameWorkflow(db,99,DateTimeOffset.UtcNow)&&service.Writes==0&&db.NativePosts(99).Length==0,
                "解除占用后自动恢复重新排片，没有生成新回执 "+State()+" "+Hint());
            using(Block()){await Tick();}
            Elapse();service.Offline=true;
            await Tick(true);
            var networkDue=Read<DateTimeOffset?>(panel,"retryDirectoryAt");
            Check(panel.ContinuousRunning&&State()=="waiting"&&creator.Directory==null&&networkDue>DateTimeOffset.UtcNow&&Due()==null,
                "排片复查遇到网络断线，把重查交给只读目录恢复，不用空目录继续排片");
            service.Offline=false;
            int before=service.Requests;
            await Tick(true);
            Check(panel.ContinuousRunning&&service.Requests==before&&service.Writes==0,"网络等待期内不重读、不发布");
            Set(panel,"retryDirectoryAt",DateTimeOffset.UtcNow.AddSeconds(-1));
            await Tick();
            Check(panel.ContinuousRunning&&State()=="waiting"&&creator.Directory!=null&&service.Requests>before&&
                Read<DateTimeOffset?>(panel,"retryDirectoryAt")==null&&service.Writes==0,
                "原授权下只读重连成功再正常排片 "+State()+" "+Hint());
            var lease=(SemaphoreSlim)typeof(CreatorWorkspace).GetField("accountLease",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            Check(lease.Wait(0),"模拟第二个工作台占用账号读锁");
            try{
                await Tick();
                Check(panel.ContinuousRunning&&Due()!=null&&queue.Current==null&&queue.NextLocal==null&&
                    queue.WorkflowSnapshot.ExecutableCount==0&&State()=="waiting","未进入工作台操作时等待，不撤销原授权");
            }finally{lease.Release();}
            Elapse();await Tick();
            Check(panel.ContinuousRunning&&Due()==null&&service.Writes==0,"工作台读锁释放后恢复重新核对");
            using(Block()){await Tick();}
            Check(Due()!=null,"再次冲突安排新一轮核对");
            typeof(CreatorWorkspace).GetMethod("CancelAutomation",Flags)!.Invoke(panel,null);
            await Tick(true);
            Check(!panel.ContinuousRunning&&Due()==null&&!timer.IsEnabled&&service.Writes==0,
                "手动停止清除本地重查，已解除占用也不能重启");
            void ArmAgain(){
                permit=NativeAutoSlot.Arm(db,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,true);
                Set(panel,"slot",permit);
                Read<CheckBox>(panel,"follow").IsChecked=true;
                timer.Start();
            }
            ArmAgain();
            using(Block()){await Tick();}
            Check(Due()!=null,"新一轮授权独立排定");
            identity.SetValue(creator,new NativeIdentity(99,"offline"));
            Elapse();await Tick();
            Check(!panel.ContinuousRunning&&Due()==null&&!timer.IsEnabled&&service.Writes==0,
                "相同 UID 的新登录不能继承排片复查资格");
            identity.SetValue(creator,user);
            ArmAgain();
            File.WriteAllText(config,"{");
            await Tick();
            Check(!panel.ContinuousRunning&&Due()==null&&!timer.IsEnabled&&queue.RankingFailed&&
                queue.RankingReadIssue==""&&service.Writes==0,"配置内容损坏不作为短暂共享冲突");
            File.WriteAllText(config,JsonSerializer.Serialize(folders));
            ArmAgain();
            using(Block()){await Tick();}
            Check(Due()!=null,"换代前确认重查已排定");
            db.Stop();db.StartDrill();Elapse();
            await Tick();
            Check(!panel.ContinuousRunning&&Due()==null&&!timer.IsEnabled&&service.Writes==0&&db.NativePosts(99).Length==0,
                "准备队列代次变化必须丢弃旧许可，不能提交或创建回执");
        }finally{
            timer.Stop();
            panel.EndSession();
        }
    }
}
