using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task InterruptedFlowChecks(){
        var previous=RuntimePaths.TestDirectory??throw new InvalidOperationException("需要隔离目录。");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(previous,"resume-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            using var db=new Store(RuntimePaths.Database);
            var entry=new BangumiEntry(401,"星港","星港",1,2026);
            const string show="resumefixture";
            db.UpsertLibraryShow(show,"星港","星港",[],"71");
            db.SaveBangumiCalendar([entry]);
            db.BindBangumi(show,401);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var control=db.Control();
            var category=new NativeCategory(27,"动画","综合动画",127);
            string Scope(long uid)=>InterruptedFlow.Fingerprint(uid,category,db.GetPostingPreferences(),
                NativeAutoSlot.Preview(db,uid),NativeAutoSlot.PreviewSingleSplits(db,uid),[]);
            var ticket=new InterruptedFlow(control.Generation,DateTimeOffset.UtcNow,Scope(99));
            Check(NativeAutoSlot.Preview(db,99).Contains((show,401,"71"))&&ticket.Matches(control,Scope(99),DateTimeOffset.UtcNow)&&!ticket.Matches(control,Scope(100),DateTimeOffset.UtcNow),
                "启动接续凭据与实际名单、账号和准备代次绑定");
            db.SetPermission(show,"upload",false);
            Check(!ticket.Matches(db.Control(),Scope(99),DateTimeOffset.UtcNow)&&NativeAutoSlot.Preview(db,99).Count==0,
                "原账号撤销投稿权限后原接续许可失效");
            db.SetPermission(show,"upload",true);
            void Save(CreatorProfile profile){
                profile.ProtectAndSave([1,2,3]);
                profile.SaveInterruptedFlow(ticket);
            }
            // No shell startup, worker, QR sign-in or network. Run the real
            // workspace's post-login synchronization using an in-memory owner.
            CreatorWorkspace Workspace(){
                var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
                Set(host,"SourceHost",new ContentControl());
                var pane=new CreatorWorkspace();
                pane.AttachFlow(host);
                return pane;
            }
            using(var saved=new CreatorProfile())Save(saved);
            var cold=Workspace();
            try{
                var stop=await cold.HandleCommandAsync("stop-workflow");
                Check(stop.Ok&&!stop.Armed&&!CreatorProfile.HasInterruptedFlow&&Read<bool>(cold,"resumeRevoked"),
                    "尚未取得登录区租约时点停止，仍撤销待接续许可");
                var start=await cold.HandleCommandAsync("start-workflow");
                var cancelled=await cold.HandleCommandAsync("stop-workflow");
                Check(start.Ok&&cancelled.Ok&&!cold.WorkflowStartRequested&&!Read<bool>(cold,"startRequestedByControl"),
                    "取消排队中的 MCP 启动也清除跳过确认标记");
            }finally{cold.EndSession();}

            foreach(var mode in new[]{"manual","stop","close","account","pause","revoked","scope","startup"}){
                using var remote=new DirectoryFixture{ChangeAccount=mode=="account",Deny=mode=="pause"};
                using var client=new NativeCreator(remote,remote);
                typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(99,"offline"));
                var panel=Workspace();
                var profile=Read<CreatorProfile>(panel,"profile");
                try{
                    Save(profile);
                    Set(panel,"client",client);
                    Set(panel,"restoredLogin",true);
                    Set(panel,"resumeOnStartup",mode!="manual");
                    if(mode=="revoked")Set(panel,"resumeRevoked",true);
                    if(mode=="scope"){
                        async Task<CreatorReply> Pause(bool paused)=>await panel.HandleCommandAsync(CreatorControlProtocol.Encode(
                            "set_scope_pause",JsonSerializer.SerializeToElement(new{scope="upload",key="",paused})));
                        var halted=await Pause(true);
                        var cleared=await Pause(false);
                        Check(halted.Ok&&cleared.Ok&&!CreatorProfile.HasInterruptedFlow&&Read<bool>(panel,"resumeRevoked"),
                            "上传暂停后再解除，旧许可不会随开关恢复");
                    }
                    // Even the positive startup path must stop at this local
                    // prerequisite. Never dispatch a real worker from a test.
                    if(mode=="startup")db.SetScopePaused("upload","",true);
                    var sync=typeof(CreatorWorkspace).GetMethod("ReadOnlySync",Flags)!
                        .CreateDelegate<Func<CancellationToken,Task>>(panel);
                    var run=typeof(CreatorWorkspace).GetMethod("Run",Flags)!
                        .CreateDelegate<Func<Func<CancellationToken,Task>,Task>>(panel);
                    var pending=run(sync);
                    if(mode=="close"){
                        Check(panel.IsSyncing,"关闭前核实目录同步仍在进行");
                        panel.EndSession();
                        Check(!CreatorProfile.HasInterruptedFlow,"关闭工作台时立即撤销许可，无需等待登录同步完成");
                    }else if(mode=="stop"){
                        Check(panel.IsSyncing,"只读登录同步处于在途状态，尚未生成投稿授权");
                        var stopped=await panel.HandleCommandAsync("stop-workflow");
                        Check(stopped.Ok&&!CreatorProfile.HasInterruptedFlow&&Read<bool>(panel,"resumeRevoked"),
                            "同步中主动停止，立即撤销接续许可");
                    }
                    await pending;
                    var status=await panel.HandleCommandAsync("status");
                    Check(!status.Armed&&!panel.WorkflowStartRequested&&!panel.ContinuousRunning&&remote.Writes==0&&
                        db.Control()==control&&db.NativePosts(99).Length==0,$"{mode} · 未启动投稿、改动准备代次或写入平台");
                    if(mode=="close"){
                        Check(status.State=="closed"&&!status.LoggedIn&&!CreatorProfile.HasInterruptedFlow,
                            "关闭后同步完成也不会恢复登录或接续");
                    }else if(mode=="account"){
                        Check(!status.LoggedIn&&!CreatorProfile.HasInterruptedFlow&&!CreatorProfile.Exists,
                            "平台读取到其他账号，工作台退出并清除旧许可");
                    }else if(mode=="pause"){
                        Check(!CreatorProfile.Paused&&CreatorProfile.HasInterruptedFlow&&remote.Requests==1&&
                            Read<DateTimeOffset?>(panel,"reconnectAt")>DateTimeOffset.UtcNow&&
                            panel.CaptureWorkflowRuntime().Gate.State=="verificationWait",
                            "启动同步遇到临时验证只预约只读复核，不提前消费接续许可");
                        var stopped=await panel.HandleCommandAsync("stop-workflow");
                        Check(stopped.Ok&&!CreatorProfile.HasInterruptedFlow&&Read<bool>(panel,"resumeRevoked")&&
                            !panel.ContinuousRunning&&remote.Requests==1,"验证期间主动停止会撤销接续许可");
                        profile.SaveVerification(default);
                    }else{
                        Check(status.LoggedIn&&panel.CurrentDirectory!=null&&remote.IdentityReads==2&&remote.ArchiveReads==2,
                            $"{mode} · 模拟账号完成目录和身份双重核对");
                        if(mode=="manual")Check(CreatorProfile.HasInterruptedFlow&&status.State=="idle",
                            "普通只读同步不会消费已有的异常接续许可");
                        else if(mode=="startup")Check(status.State=="held"&&!CreatorProfile.HasInterruptedFlow&&
                            Read<TextBlock>(panel,"automaticHint").Text.Contains("暂停"),
                            "异常启动确实进入原生前置核对，上传范围已暂停便拒绝接续");
                        else Check(status.State!="held"&&!CreatorProfile.HasInterruptedFlow,
                            $"{mode} · 接续已撤销，晚到的登录同步结果不会再次启动");
                    }
                }finally{
                    panel.EndSession();
                    if(mode=="startup")db.SetScopePaused("upload","",false);
                }
                Check(!CreatorProfile.HasInterruptedFlow&&panel.CaptureWorkflowRuntime().Gate.State=="closed",
                    $"{mode} · 工作台正常关闭，许可已撤销");
            }
            var button=Workspace();
            try{
                Save(Read<CreatorProfile>(button,"profile"));
                Read<Button>(button,"cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!CreatorProfile.HasInterruptedFlow&&Read<bool>(button,"resumeRevoked"),
                    "工作台取消按钮撤销未消费的启动许可");
            }finally{button.EndSession();}
        }finally{RuntimePaths.TestDirectory=previous;}
    }
}
