using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task ArchiveRecheckChecks(){
        await BatchTransferChecks();
        var rows=Enumerable.Range(1,51).Select(i=>new DirectoryVideo(i,$"BV{i:D10}",$"第{i}话",0,"已公开")).ToArray();
        var original=new CreatorDirectory(DateTimeOffset.UtcNow,rows,[],2);
        int reads=0,guards=0;
        Task Verify(DirectoryVideo[] actual,int? total=null)=>NativeCreator.RecheckArchives(original,index=>{
            reads++;
            return Task.FromResult(JsonSerializer.Serialize(new{code=0,total=total??actual.Length,
                rows=actual.Skip((index-1)*50).Take(50).Select(v=>new{aid=v.Aid,bvid=v.Bvid,title=v.Title,state=v.State,reason=v.Reason})}));
        },()=>guards++);
        var reordered=rows.Reverse().ToArray();
        await Verify(reordered);
        Check(reads==2&&guards==3,"提交复核允许跨页重排，仍逐页检查授权及完整名单");
        async Task Reject(DirectoryVideo[] current,string label,int? total=null){
            try{await Verify(current,total);throw new Exception("未拦截 "+label);}
            catch(InvalidDataException){Check(true,"提交前阻止 "+label);}
        }
        foreach(var (change,reason) in new (DirectoryVideo,string)[]{
            (rows[0] with{Aid=101},"替换 AID"),(rows[0] with{Bvid="BV0000000301"},"改变 BVID"),
            (rows[0] with{State=-30},"审核状态变更"),(rows[0] with{Reason="已调整"},"平台说明变化"),
            (rows[0] with{Title="新标题"},"标题变化"),(rows[50],"跨页重复同一条稿件")})
            await Reject([..reordered[..^1],change],reason);
        await Reject(reordered[..^1],"末页遗漏稿件",rows.Length);
        await Reject(reordered,"总数变化",rows.Length+1);
    }
    static async Task FlowSafetyChecks(Store db,MainWindow host){
        var clock=DateTimeOffset.UtcNow;
        Check(CreatorWorkspace.NextReadDeadline(clock.AddMinutes(5),null,clock.AddSeconds(5),clock.AddMinutes(2))==clock.AddSeconds(5)&&
            CreatorWorkspace.NextReadDeadline(null,null,null,clock)==clock&&
            CreatorWorkspace.NextReadDeadline(null,null,null,clock.AddMinutes(5),clock)==clock&&
            CreatorWorkspace.NextReadDeadline(null,clock.AddMinutes(5),null,null,clock)==clock.AddMinutes(5)&&
            CreatorWorkspace.NextReadDeadline(clock.AddMinutes(3),clock.AddMinutes(5),clock,clock)==clock.AddMinutes(5)&&
            CreatorWorkspace.NextReadDeadline(clock.AddMinutes(5),clock.AddMinutes(3),clock,clock)==clock.AddMinutes(5),
            "原稿删除分批续查、完整目录复查独立唤醒，不提前绕过网络与回执退避");
        Check(CreatorWorkspace.NextReadDeadline(clock.AddMinutes(8),null,null,null,clock.AddMinutes(4),clock)==clock&&
            CreatorWorkspace.NextReadDeadline(null,null,clock,null,null,clock.AddMinutes(4))==clock&&
            CreatorWorkspace.NextReadDeadline(null,clock.AddMinutes(5),null,null,null,clock)==clock.AddMinutes(5)&&
            CreatorWorkspace.NextReadDeadline(null,null,null,null,null,clock.AddMinutes(1),clock)==clock&&
            CreatorWorkspace.NextReadDeadline(null,clock.AddMinutes(2),null,null,null,null,clock)==clock.AddMinutes(2)&&
            CreatorWorkspace.PriorityRecheckLabel(clock,clock).Contains("确认未提交")&&
            CreatorWorkspace.PriorityRecheckLabel(clock.AddMinutes(1),clock).Contains("保留上传顺序"),
            "优先稿 406 到时核对完整目录，保留更早检查与已有平台等待");
        Check(NativeCreator.RetryMembershipItem(new InvalidDataException("单稿详情 404"))&&
            !NativeCreator.RetryMembershipItem(NativeCreator.AutomationPause("账号范围变化")),
            "单稿详情缺失只延后该稿，账号或授权范围变化仍暂停");
        using var service=new DirectoryFixture{IncludeSeasons=true};
        using var creator=new NativeCreator(service,service);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        var data=await creator.Sync(null,default);
        await creator.LoadCategories(default);
        var panel=new CreatorWorkspace();
        Set(panel,"client",creator);
        panel.AttachFlow(host);
        Task Invoke(string name,params object[] values)=>(Task)typeof(CreatorWorkspace).GetMethod(name,Flags)!.Invoke(panel,values)!;
        bool MayFollow(long aid)=>(bool)typeof(CreatorWorkspace).GetMethod("CanFollow",Flags)!.Invoke(panel,[aid,71L,1])!;
        try{
            var refresh=typeof(CreatorWorkspace).GetMethod("Refresh",Flags)!
                .CreateDelegate<Func<CancellationToken,Task>>(panel);
            service.Offline=true;
            await Invoke("Run",refresh);
            Check(!panel.ContinuousRunning&&panel.CurrentUid==99&&panel.CurrentDirectory==null&&
                panel.StageLabel.Contains("自动核对目录")&&Read<TextBlock>(panel,"status").Text.Contains("不会投稿")&&
                service.Writes==0,"仅同步期间断线，保留账号并安排只读恢复，不启动投稿授权");
            service.Offline=false;
            await Invoke("ReconnectReadOnly");
            Check(panel.CurrentDirectory!=null&&!panel.ContinuousRunning&&!panel.StageLabel.Contains("自动核对目录")&&
                service.Writes==0,"只读计时器成功复查登录及目录，不恢复旧授权");
            data=panel.CurrentDirectory!;
            var diagnostic=new CreatorFlowIssue("读目录").Details(new HttpRequestException(HttpRequestError.ConnectionError,
                "do-not-log",new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset)));
            Check(diagnostic.Contains("ConnectionReset")&&!diagnostic.Contains("do-not-log"),
                "诊断区分连接重置与拒绝，不保存原始异常及地址");
            Set(panel,"step",new CreatorFlowIssue("获取单集中文简介",401,5));
            Set(panel,"nextAfterReceipt",DateTimeOffset.UtcNow.AddMinutes(2));
            Check(panel.StageLabel.Contains("第 5 集简介暂缓")&&!panel.StageLabel.Contains("回执"),
                "简介暂缓与投稿受理等待在概览中区分");
            Set(panel,"nextAfterReceipt",null);
            db.SetScopePaused("preparation","",true);
            db.SetScopePaused("upload","",true);
            int requests=service.Requests;
            await Invoke("StartFlow",false);
            var hint=Read<TextBlock>(panel,"flowHint").Text;
            Check(hint.Contains("准备")&&hint.Contains("上传")&&hint.Contains("解除暂停")&&
                requests==service.Requests&&!panel.ContinuousRunning,"启动前明确提示准备和上传暂停，不误报空名单或请求网络");
            db.SetScopePaused("preparation","",false);
            db.SetScopePaused("upload","",false);
            Set(panel,"waitingForFlow",true);
            Check(panel.CancelForScopePause("已暂停上传")&&!Read<bool>(panel,"waitingForFlow")&&
                Read<TextBlock>(panel,"flowHint").Text=="已暂停上传","启动等待期暂停撤销本次请求");
            using var fixture=new Store(Path.Combine(RuntimePaths.TestDirectory!,"scope.db"));
            fixture.UpsertLibraryShow("local","星港乙","星港乙",[],"71");
            fixture.SaveBangumiCalendar([new(901,"星港乙","星港乙",1,2026)]);
            fixture.BindBangumi("local",901);
            foreach(string field in new[]{"tracking","download","upload"})fixture.SetPermission("local",field,true);
            fixture.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            fixture.StartDrill();
            NativeAutoSlot Arm()=>NativeAutoSlot.Arm(fixture,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,true);
            var permit=Arm();
            var stamp=fixture.Control();
            var local=new LocalQueueEntry(new("local",8,"input.mp4",123,DateTime.UtcNow),901,1,71,"星港乙","render.mp4","第8话","新增","简中");
            fixture.SetScopePaused("upload","",true);
            var checkedAt=DateTimeOffset.UtcNow;
            Check(permit.SameWorkflow(fixture,99,checkedAt)&&fixture.Control()==stamp&&
                fixture.PostingHoldActive(99,checkedAt)&&!permit.SameScope(fixture,99,checkedAt),
                "仅暂停上传允许同账号继续接收、出片和合集检查，禁止领取和提交");
            Check(!permit.SameWorkflow(fixture,98,checkedAt)&&permit.Count==1,"上传暂停时不能更换账号或移除正在检查的作品");
            Check(CreatorWorkspace.LocalScopeCurrent(fixture,99,local,permit)&&!CreatorWorkspace.LocalScopeCurrent(fixture,98,local,permit)&&
                !CreatorWorkspace.LocalScopeCurrent(fixture,99,local,null),"上传暂停保留在途本地出片的核验权限，不扩展到其他账号或无授权任务");
            fixture.SetScopePaused("preparation","",true);
            Check(!permit.SameWorkflow(fixture,99,checkedAt)&&!CreatorWorkspace.LocalScopeCurrent(fixture,99,local,permit),"停止准备仍撤销当前工作权限");
            fixture.SetScopePaused("preparation","",false);
            fixture.SetScopePaused("upload","",false);
            Check(permit.SameScope(fixture,99,checkedAt)&&!fixture.PostingHoldActive(99,checkedAt)&&fixture.Control()==stamp,
                "只解除上传暂停后同一流程即可继续，不重新全量启动");
            var reject=new DirectoryVideo(707,"BV0000000707","星港乙 第7话",-2,"退回仅自见 · 稿件中发现问题。");
            var review=new NativeReview(99,71,7,707,reject.Bvid,reject.Title,0,false,NativeReview.First,reject.Reason);
            var parallelDirectory=new CreatorDirectory(DateTimeOffset.UtcNow,[reject],[],1);
            var transferring=new CreatorQueueItem(0,"71","星港乙",8,"第8话","8.mp4","done","pending",false,false,false,false,null,true);
            var publicPost=new NativePost(99,72,2,"第2话",new string('a',64),602,"BV0000000602","等待排序",DateTimeOffset.UtcNow);
            var membershipDirectory=new CreatorDirectory(DateTimeOffset.UtcNow,
                [new(602,publicPost.Bvid,publicPost.Title,0,"")],[new(72,"其他合集",0,1,[602],true)],1);
            Check(CreatorWorkspace.CanMaintainDuringUpload(publicPost,transferring,membershipDirectory,99),
                "上传期间允许已核实公开的其他合集回执入集核序，无需五分钟");
            Check(!CreatorWorkspace.CanMaintainDuringUpload(publicPost,transferring with{Collection="72"},membershipDirectory,99)&&
                !CreatorWorkspace.CanMaintainDuringUpload(publicPost,transferring,membershipDirectory,100)&&
                !CreatorWorkspace.CanMaintainDuringUpload(publicPost,transferring,membershipDirectory with{Videos=[membershipDirectory.Videos[0] with{State=-30}]},99)&&
                !CreatorWorkspace.CanMaintainDuringUpload(publicPost,transferring,membershipDirectory with{Seasons=[]},99),
                "同合集交接串行，错账号、未公开、缺合集均不并行写入");
            Check(CreatorWorkspace.EligibleForParallel(review,transferring,parallelDirectory)&&
                CreatorWorkspace.EligibleForParallel(review,null,parallelDirectory)&&
                !CreatorWorkspace.EligibleForParallel(review,transferring with{Episode=7},parallelDirectory),
                "上传时后台可处理其他集，额度等待时可出片，同集禁止并发");
            Check(!CreatorWorkspace.EligibleForParallel(review with{Passed=true},transferring,parallelDirectory)&&
                !CreatorWorkspace.EligibleForParallel(review with{Output="done.mp4"},transferring,parallelDirectory)&&
                !CreatorWorkspace.EligibleForParallel(review,transferring,parallelDirectory with{Videos=[]})&&
                !CreatorWorkspace.EligibleForParallel(review,transferring,parallelDirectory with{Videos=[reject with{State=0}]}),
                "后台跳过已通过、有成片、目录缺失及过期回执");
            var time=DateTimeOffset.UtcNow;
            var until=fixture.StartUploadQuota(99,time);
            try{permit.Take(fixture,99,transferring,creator.Categories.Single(),time);throw new Exception("未拦截额度耗尽");}
            catch(UploadQuotaWaitException ex){
                Check(ex.Uid==99&&ex.Until==until&&permit.ValidAt(time)&&permit.Accepted==0,
                    "限额暂停不消费本次授权，也不计入已受理");
            }
            Set(panel,"slot",permit);
            typeof(CreatorWorkspace).GetMethod("WaitForQuota",Flags)!.Invoke(panel,[permit,creator.Account,until]);
            Check(panel.StageLabel.Contains("投稿额度已满")&&panel.StageLabel.Contains(until.ToLocalTime().ToString("MM-dd HH:mm:ss"))&&
                Read<DateTimeOffset?>(panel,"nextAfterReceipt")<=time.AddMinutes(31),
                "额满界面显示到期时间，本次全流程仍保留半小时回查");
            Set(panel,"quotaUntil",null);
            Set(panel,"nextAfterReceipt",null);
            Set(panel,"autoState","idle");
            Check(CreatorWorkspace.StartTargets(permit,null,local).SetEquals([71L]),"仅有待出片原片时锁定已授权的目标合集");
            Check(CreatorWorkspace.StartTargets(permit,null,local with{Subject=902}).Count==0&&
                CreatorWorkspace.StartTargets(permit,null,local with{Collection=72}).Count==0,"不复用错番或错合集的本地目标");
            var queue=Read<AutoQueuePanel>(panel,"queue");
            var plan=NativeLibraryQueue.Build(db,data,99,default) with{Pending=[local]};
            typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(queue,plan);
            Set(panel,"slot",permit);
            queue.Scope=permit;
            Set(panel,"recentlyChecked",data);
            Set(panel,"checkedAt",DateTimeOffset.UtcNow);
            service.MemberReads.Clear();
            await Invoke("RefreshDirectory",CancellationToken.None,false,true);
            var summary=Read<TextBlock>(panel,"summary").Text;
            Check(service.MemberReads.SequenceEqual([71])&&creator.MemberChecks==(1,2)&&summary.Contains("实查 1 个")&&summary.Contains("复用 2 个"),
                "实际启动重查待出片合集，显示实查与复用数量");
            int picks=0;
            queue.Picked+=_=>picks++;
            var prepared=queue.NativePlan;
            queue.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,queue));
            Check(picks==0&&prepared!=null&&ReferenceEquals(queue.NativePlan,prepared),
                "后台已完成排片后首次显示工作台，不重复扫描或清空候选");
            Read<HashSet<long>>(panel,"standaloneAccepted").Add(92);
            Check(MayFollow(91)&&MayFollow(92)&&!panel.CancelForScopePause("不相关","other")&&panel.ContinuousRunning,
                "暂停名单之外的作品不撤销当前授权");
            Check(panel.CancelForScopePause("已暂停本番","local")&&!permit.ValidAt(DateTimeOffset.UtcNow)&&!panel.ContinuousRunning&&
                !MayFollow(91)&&MayFollow(92)&&!panel.CancelForScopePause("重复暂停"),
                "停止撤销全流程入集权限，仅保留独立投稿的回查权限");
            Set(panel,"slot",Arm());
            Set(panel,"followBeforeFlow",false);
            Check(panel.CancelForScopePause("已暂停")&&Read<CheckBox>(panel,"follow").IsChecked==false&&!MayFollow(92),
                "停止后恢复原先关闭的单独回查选项");
            var original=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅使用隔离库");
            var blocked=Directory.CreateDirectory(Path.Combine(original,"unreadable-receipt")).FullName;
            Directory.CreateDirectory(Path.Combine(blocked,"offline.db"));
            var token=Arm();
            Set(panel,"slot",token);
            var scan=Read<System.Windows.Threading.DispatcherTimer>(panel,"localScan");
            scan.Start();
            try{
                Func<CancellationToken,Task> fault=_=>{RuntimePaths.TestDirectory=blocked;return Task.CompletedTask;};
                await Invoke("Run",fault);
            }finally{RuntimePaths.TestDirectory=original;}
            Check(!token.ValidAt(DateTimeOffset.UtcNow)&&!panel.ContinuousRunning&&!scan.IsEnabled&&
                Read<string>(panel,"autoState")=="held"&&Read<TextBlock>(panel,"journalStatus").Text.Contains("自动操作已停止"),
                "本机回执不可读时实际撤销授权并停止轮询，状态与按钮一致");
            Check(service.Writes==0,"暂停和回查授权测试均未发出任何写请求");
        }finally{
            db.SetScopePaused("preparation","",false);
            db.SetScopePaused("upload","",false);
            panel.EndSession();
        }
    }
}
