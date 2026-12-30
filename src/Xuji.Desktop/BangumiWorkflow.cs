using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    internal void SyncPostingPriority(DispatchSettings saved){
        // Keep an unsaved mode choice while reflecting the shared priority.
        PriorityChoice.SelectedIndex=(int)saved.Priority;
        AppliedMode.Text="已保存："+saved.Label+" · "+saved.PriorityLabel;
        DispatchRows.ItemsSource=null;
        RepairSummary.Text="";
        DispatchSummary.Text="投稿工作台已同步优先级，请重新预览待办。";
    }
    long? ownedPreparation;
    DispatchSettings? previousDispatch;
    SourceWorkspace FlowSources=>(SourceWorkspace)(SourceHost.Content??=new SourceWorkspace());
    internal bool PreparingFlow=>!stopping&&!exiting&&SourceHost.Content is SourceWorkspace {DownloadsRunning:true};
    internal string? PreparationFailure=>(SourceHost.Content as SourceWorkspace)?.FlowFailure;
    internal CreatorWorkflowStageSnapshot[] PreparationStages=>
        (SourceHost?.Content as SourceWorkspace)?.WorkflowStages??[];

    internal void CheckPreparation(Store db){
        if(starting||stopping||exiting||ownedPreparation!=null)
            throw new InvalidOperationException("主队列正在切换状态，请等待完成。");
        var state=db.Control();
        if(state.Intent!="stopped"&&(state.Intent!="simulation"||db.Dispatch().Mode!=WorkMode.Prepare))
            throw new InvalidOperationException("请先全部停止当前队列，全流程将使用本机准备队列。");
        if(db.ConfiguredEncoder()==null)throw new InvalidOperationException("请先在环境与路径中配置 FFmpeg 和 ffprobe。");
        if(AutoTailSettings.Issue(AutoTailKind.Quick) is {Length:>0} issue)
            throw new InvalidOperationException("快速版拼接素材需核对。"+issue+" 请到「剪辑与素材」修改。");
        if(!FlowSources.CanStartDownloads)
            throw new InvalidOperationException("请先停止单独查集或下载，并确认短版片尾可用。");
    }

    internal async Task StartFlowPreparation(Func<bool> consentCurrent){
        if(!consentCurrent())throw new InvalidOperationException("启动授权已取消，未启动队列。");
        using var db=new Store(RuntimePaths.Database);
        CheckPreparation(db);
        var board=FlowSources;
        try{
            if(db.Control().Intent=="stopped"){
                previousDispatch=db.Dispatch();
                db.SetDispatch(previousDispatch with{Mode=WorkMode.Prepare});
                ownedPreparation=db.Control().Generation+1;
                LoadDispatch();
            }
            await StartDesktop("run-queue");
            var state=db.Control();
            if(exiting||stopping||!consentCurrent()||state.Intent!="simulation"||db.Dispatch().Mode!=WorkMode.Prepare||
                ownedPreparation is long generation&&state.Generation!=generation)
                throw new InvalidOperationException("后台启动未确认或授权已取消。"+Status.Text);
            board.StartDownloads();
            if(!board.DownloadsRunning)throw new InvalidOperationException("查集或接收任务未能启动，请查看「我的追番」。");
            Status.Text="已启动 Bangumi 查集、下载与出片。投稿进度见 B 站工作台。";
        }catch{EndFlowPreparation();throw;}
    }
    internal void EndFlowPreparation(){
        if(SourceHost.Content is SourceWorkspace board)board.StopWork();
        var expected=ownedPreparation;
        var previous=previousDispatch;
        ownedPreparation=null;previousDispatch=null;
        if(expected==null||previous==null)return;
        // A user-started preparation queue is never owned or stopped by this grant.
        // A later global stop or mode change also takes precedence over restoration.
        using var db=new Store(RuntimePaths.Database);
        var state=db.Control();
        if(state==("simulation",expected.Value)&&db.Dispatch().Mode==WorkMode.Prepare){
            SuspendWorkerChecks();
            db.Stop();
            state=db.Control();
        }
        if(state.Intent=="stopped"&&(state.Generation==expected-1||state.Generation==expected+1)&&
            db.Dispatch().Mode==WorkMode.Prepare){
            db.SetDispatch(previous);
            LoadDispatch();
        }
        if(!stopping&&!exiting){Status.Text="全流程已停止，保留成片、回执和追踪名单。";Refresh();}
    }
}

public sealed partial class CreatorWorkspace {
    MainWindow? flowOwner;
    internal long CurrentUid=>client?.Account?.Uid??0;
    internal CreatorDirectory? CurrentDirectory=>client?.Directory;
    internal bool IsSyncing=>running!=null;
    internal string StageLabel {
        get {
            if(closed)return "工作台已关闭";
            if(waitingForFlow)return "正在核对启动条件";
            if(running!=null){
                if(splitRendering.Length>0)return splitRendering;
                if(splitUploading.Length>0)return splitUploading+(bar.IsIndeterminate?"":$" · 总进度 {bar.Value:P0}")+ParallelReviewLabel;
                if(autoState=="transferring"&&!bar.IsIndeterminate)return
                    (bar.Value>=1?"文件已传完 · 正在核对投稿":$"正在上传 · {bar.Value:P0}")+ParallelReviewLabel;
                return step.Stage;
            }
            if(CreatorProfile.Paused)return "已暂停自动操作";
            if(VerificationPending)return VerificationLabel;
            if(reconnectAt is {} readAt)return $"{readAt.ToLocalTime():HH:mm:ss} 自动"+(reconnectUid>0?"核对目录":"核验本机登录");
            if(autoState=="held")return $"已暂停 · {step.Stage}";
            if(CurrentUid==0)return "待登录";
            if(retryDirectoryAt is {} retry){
                var at=nextAfterReceipt is {} pending&&pending>retry?pending:retry;
                if(deferredTransferEpisode>0)return $"第 {deferredTransferEpisode} 集未提交 · {at.ToLocalTime():HH:mm:ss} 重新核对目录";
                return $"等待重查目录 · {at.ToLocalTime():HH:mm:ss}";
            }
            if(CurrentQuota is {} until)return QuotaLabel(until)+ParallelReviewLabel;
            if(nextAfterReceipt is {} resume&&step is {Stage:"获取单集中文简介",Episode:>0})
                return $"第 {step.Episode} 集简介暂缓 · {resume.ToLocalTime():HH:mm:ss} 继续排片"+ParallelReviewLabel;
            if(quickHandoff)return "接续排片 · 审核单独回查"+ParallelReviewLabel;
            if(slot is {Continuous:true}&&parallelSeries==null&&!ParallelReviewRunning&&
                !fullReadRequired&&queue.WaitingSeriesLabel is {Length:>0} waiting)
                return waiting+(nextAfterReceipt is {} next?$" · {next.ToLocalTime():HH:mm:ss} 回查":" · 等待可投稿件");
            if(nextAfterReceipt is {} due)return $"等待回查回执 · {due.ToLocalTime():HH:mm:ss}"+ParallelReviewLabel;
            if(ParallelReviewRunning)return "正在准备修订成片"+ParallelReviewLabel;
            if(parallelSeries!=null)return "分 P "+ParallelSeriesLabel;
            if(CurrentDirectory==null)return "等待完整同步";
            if(slot!=null)return "等待可投成片";
            if(autoState=="cancelled")return "自动流程已停止";
            return submit.IsEnabled&&queue.Current is {} row?$"第 {row.Episode} 集已就绪":"已同步 · 自动流程未启动";
        }
    }
    internal bool ContinuousRunning=>slot is {Continuous:true};
    internal string ActiveFlowLabel=>slot is {Continuous:true} grant?
        $"Bangumi 全流程 · {ScopeLabel(grant)} · 已受理 {grant.Accepted} 条 · "+
        (queue.Priority switch{PriorityMode.Repairs=>"补档优先",PriorityMode.Gaps=>"缺口优先",_=>"常规顺序"}):"";
    readonly Button flow=Button("启动 Bangumi 全流程…");
    readonly Button reviewBindings=Button("核对待关联名单…");
    const string FlowSteps="按 Bangumi 名单优先核验本地原片和成片，缺集再下载。查重后投稿，按需建合集，公开后自动入集并排序。";
    readonly TextBlock flowHint=Note(FlowSteps);
    readonly Border flowStrip=new(){Visibility=Visibility.Collapsed,CornerRadius=new CornerRadius(10),
        Margin=new Thickness(4,0,4,9),Padding=new Thickness(7,5,9,5),Background=CreatorVisual.AccentSurface};
    bool waitingForFlow;
    bool flowAttached;
    // A request from the shell may arrive while the creator workspace is still
    // restoring the saved account or synchronizing its directory. Keep that
    // intent here and consume it exactly once when the workspace becomes ready;
    // otherwise the shell click appears to do nothing and the user must click
    // the in-page button a second time.
    bool startRequested;
    bool startRequestScheduled;
    // MCP start requests are already explicitly authorized by the caller. They
    // still run the same native checks and never enable cleanup/deletion, but do
    // not leave the request waiting for a second click in the desktop dialog.
    bool startRequestedByControl;
    internal bool WorkflowStartRequested=>startRequested||waitingForFlow;
    internal void ApplySavedPriority(PriorityMode mode){
        if(slot==null&&!waitingForFlow&&!controlling&&running==null)queue.ChoosePriority(mode);
    }
    internal void AttachFlow(MainWindow host){
        flowOwner=host;
        flowStrip.Visibility=Visibility.Visible;
        Controls();
    }
    // Navigation shortcuts can bring the active workflow into view, never toggle it off.
    internal void RequestWorkflow(){
        if(closed||ContinuousRunning)return;
        if(slot is not null){
            flowHint.Text=slot.Continuous?"全流程已在运行。":"单次投稿正在运行，请等待当前任务结束。";
            return;
        }
        startRequested=true;
        if(waitingForFlow){Controls();return;}
        if(!flow.IsEnabled){
            flowHint.Text="已收到全流程启动请求；"+(
                rights.SelectedIndex!=0?"全流程需选择自制并确认发布权。":
                CurrentUid==0&&!IsSyncing?"请先登录，再启动全流程。":
                IsSyncing?"当前操作尚未完成，请等待工作台就绪。":StageLabel);
            flowHint.Text+=" 就绪后会自动启动，无需再次点击。";
            Controls();
            return;
        }
        startRequested=false;
        flow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,flow));
    }
    internal CreatorReply RequestWorkflowFromControl(){
        CreatorReply Reply(bool ok,string state,string message)=>new(ok,state,message,client?.Account is not null,
            slot is not null,running is not null||controlling,flow.IsEnabled,queue.Current?.Episode??0,receiptCount)
            {Workflow=CaptureWorkflowRuntime()};
        if(closed)return Reply(false,"closed","工作台已关闭。");
        if(ContinuousRunning)return Reply(true,"running","Bangumi 全流程已经在运行。");
        if(slot is not null)return Reply(false,"busy","单次投稿正在运行，当前不能启动全流程。");
        startRequested=true;
        startRequestedByControl=true;
        ScheduleRequestedWorkflow();
        Controls();
        if(ContinuousRunning)return Reply(true,"running","Bangumi 全流程已启动。");
        if(waitingForFlow||startRequested)return Reply(true,"starting",flowHint.Text);
        return Reply(false,"blocked",string.IsNullOrWhiteSpace(flowHint.Text)?"启动请求未能进入工作台。":flowHint.Text);
    }
    async Task StartRequestedWorkflow(){
        if(!startRequested||startRequestScheduled||closed||ContinuousRunning||waitingForFlow||reconnectAt!=null||VerificationPending||
            slot is not null||running is not null)return;
        if(client?.Account is null||IsSyncing||rights.SelectedIndex!=0||CreatorProfile.Paused){
            Controls();
            return;
        }
        // A shell/MCP start can arrive while the saved login has been restored
        // but its creator directory has not been read yet. Previously this
        // branch only refreshed controls, leaving the request permanently
        // pending while rendering continued. Sync the existing account here,
        // then consume the same request without requiring another click.
        if(client.Directory is null){
            startRequestScheduled=true;
            try{await Run(ReadOnlySync);}
            finally{startRequestScheduled=false;Controls();}
            return;
        }
        startRequestScheduled=true;
        startRequested=false;
        bool bypassConfirmation=startRequestedByControl;
        startRequestedByControl=false;
        try{await StartFlow(bypassConfirmation);}
        finally{startRequestScheduled=false;Controls();}
    }
    void ScheduleRequestedWorkflow(){
        if(!startRequested||closed||startRequestScheduled||reconnectAt!=null||VerificationPending)return;
        _=Dispatcher.InvokeAsync(StartRequestedWorkflow);
    }
    void AddFlow(DockPanel panel){
        flow.Name="StartBangumiFlow";
        flow.FontWeight=FontWeights.SemiBold;
        flow.ToolTip="确认名单、账号及分区后连续处理已核验原片与新下载，旧稿队列不参与首发。";
        var strip=new DockPanel();
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Children={flow,reviewBindings}};
        DockPanel.SetDock(actions,Dock.Left);strip.Children.Add(actions);
        strip.Children.Add(flowHint);
        flowStrip.Child=strip;
        DockPanel.SetDock(flowStrip,Dock.Top);panel.Children.Add(flowStrip);
        reviewBindings.Click+=(_,_)=>{
            try{
                if(new BangumiReviewWindow{Owner=Window.GetWindow(this)}.ShowDialog()==true)
                    flowHint.Text="已关联所选条目，下次排片将重新核对名单。";
            }catch(Exception ex){flowHint.Text="核对表读取失败。"+ex.Message;}
        };
        flow.Click+=async(_,_)=>{
            if(slot is {Continuous:true}||waitingForFlow){CancelAutomation();return;}
            await StartFlow();
        };
    }
    Task StartFlow(bool bypassConfirmation=false)=>BeginVerifiedFlow(bypassConfirmation,null);
    async Task BeginVerifiedFlow(bool bypassConfirmation,InterruptedFlow? resume){
        if(flowOwner is not {} desktop||closed||running!=null||controlling||slot!=null||waitingForFlow||
            client?.Account is not {} account||client.Directory==null||CreatorProfile.Paused||rights.SelectedIndex!=0)return;
        startRequested=false;
        waitingForFlow=true;
        Controls();
        try{
            using var db=new Store(RuntimePaths.Database);
            var paused=db.Pauses().Where(p=>p.Paused).ToArray();
            var blocked=paused.Where(p=>p.Scope is "preparation" or "upload")
                .Select(p=>p.Scope=="preparation"?"准备":"上传").Distinct().ToArray();
            if(blocked.Length>0)
                throw new InvalidOperationException($"当前已暂停{string.Join("和",blocked)}。请先在主窗解除暂停，再重新确认启动全流程。");
            desktop.CheckPreparation(db);
            var approved=NativeAutoSlot.Preview(db,account.Uid);
            var episodes=NativeAutoSlot.PreviewSingleSplits(db,account.Uid);
            if(approved.Count==0&&episodes.Count==0&&paused.Any(p=>p.Scope=="show"))
                throw new InvalidOperationException("当前没有可投稿作品。请在主窗核对已暂停的作品和追踪、下载、投稿开关，解除暂停后重新确认。");
            if(approved.Count==0&&episodes.Count==0)throw new InvalidOperationException("当前没有已绑定 Bangumi 且追踪、下载、投稿全开的作品。");
            int pending=approved.Count(x=>x.Collection=="");
            var shows=db.Shows().Where(x=>!Store.IsOfflineSample(x)).ToList();
            int unbound=shows.Count(x=>x.Tracking&&x.Download&&x.Upload&&db.BangumiFor(x.Id)==null);
            var category=tid.SelectedItem as NativeCategory;
            if(category is not {Animation:true}||!client.Categories.Contains(category))
                throw new InvalidOperationException("请先选择本账号可用的动画分区。");
            var snapshot=client.Directory;
            flowHint.Text="正在核对历史合集、现有成员和恢复条件…";
            var missing=await Task.Run(()=>{
                using var read=new Store(RuntimePaths.Database);
                return MissingSeasons.Preview(read,account.Uid,snapshot)
                    .Where(x=>(x.Ready||x.WaitingForPublic)&&approved.Contains((x.Show,x.Subject,x.CurrentId.ToString()))).ToArray();
            });
            if(!Current()||client?.Directory!=snapshot)return;
            int intake=shows.Count(s=>s.Tracking&&s.Download&&db.BangumiFor(s.Id)>0);
            var names=shows.ToDictionary(s=>s.Id,s=>s.Site);
            bool Current()=>waitingForFlow&&!closed&&client?.Account==account&&!CreatorProfile.Paused&&
                rights.SelectedIndex==0&&running==null&&slot==null&&
                (resume==null||!resumeRevoked&&db.Control()==("simulation",resume.Generation)&&db.Dispatch().Mode==WorkMode.Prepare);
            bool allowCleanup=false;
            bool allowResume=false;
            string Scope()=>InterruptedFlow.Fingerprint(account.Uid,category,queue.SelectedPreferences,approved,episodes,missing);
            if(resume!=null&&(!Equals(tid.SelectedItem,category)||!resume.Matches(db.Control(),Scope(),DateTimeOffset.UtcNow)))
                throw new InvalidOperationException("上次接续许可已过期，或队列、帐号、分区及名单有变化。请核对后重新启动。");
            if(!bypassConfirmation){
                var request=new FlowStartWindow($"{account.Name}（{account.Uid}） · {category.Label}",intake,approved.Count,
                    pending,unbound,RecoveryNotice(missing),account.Uid>0&&client.Account==account&&!CreatorProfile.Paused,
                    episodes.Select(a=>$"{names.GetValueOrDefault(a.Show,"待核作品")} · 仅第 {a.Episode} 集分 P，其余集仍停投").Order()
                        .Concat(approved.Select(a=>$"{names.GetValueOrDefault(a.Show,"待核作品")}  ·  Bangumi {a.Subject}").Order()).ToArray(),
                    queue.SelectedPreferences.Description,episodes.Count){
                        Owner=desktop};
                if(request.ShowDialog()!=true||!Current()||client?.Directory!=snapshot)return;
                allowCleanup=request.AllowCleanup;
                allowResume=request.AllowResume;
            }
            flowHint.Text="正在启动本机准备队列，尚未投稿…";
            await desktop.StartFlowPreparation(Current);
            flowAttached=true;
            if(!Current())throw new InvalidOperationException("本次全流程启动已取消。");
            var permit=NativeAutoSlot.Arm(db,account.Uid,category,true,DateTimeOffset.UtcNow,true,allowCleanup);
            if(!approved.SetEquals(permit.Approved)||!episodes.SetEquals(permit.ApprovedSingleSplits))throw new InvalidOperationException("名单或合集有变化，请重新核对。");
            if(resume!=null&&(!Current()||!resume.Matches(db.Control(),Scope(),DateTimeOffset.UtcNow)||!Equals(tid.SelectedItem,category)||client?.Directory!=snapshot))
                throw new InvalidOperationException("接续期间投稿范围发生变化，已停止。");
            if(allowResume&&remember.IsChecked==true&&CreatorProfile.Exists)
                profile.SaveInterruptedFlow(new(db.Control().Generation,DateTimeOffset.UtcNow,Scope()));
            if(resume!=null)rememberNote.Text="已核对上次中断的任务并接续。一次性许可已用完，自动删除保持关闭。";
            slot=permit;queue.Scope=permit;
            cleanupGrant=permit;
            AllowRecovery(snapshot,missing);
            followBeforeFlow=follow.IsChecked==true;
            follow.Content="本次全流程自动回查、入集并按集号排序";
            follow.IsChecked=true;
            automaticHint.Text=$"全流程运行中 · {ScopeLabel(permit)} · 正在核对账号、回执与本次合集。";
            localScan.Start();
            _=CheckLockedArchives(client,account,permit,snapshot);
            // The first account sync can precede authorization of this flow.
            // Revisit preview work even if the next receipt refresh is far away.
            ScheduleMosaic();
        }catch(Exception ex){
            if(!waitingForFlow&&autoState=="cancelled"){ReleaseFlow();return;}
            Disarm("held",ex is InvalidOperationException or InvalidDataException?ex.Message:"未能启动全流程，请核对资料库、账号及后台。");
        }finally{waitingForFlow=false;Controls();}
        if(slot is {Continuous:true})await ScanQueue(true,true,true);
    }
    void ReleaseFlow(){
        if(!flowAttached)return;
        flowAttached=false;
        try{flowOwner?.EndFlowPreparation();}
        catch{status.Text="投稿已停止，未确认准备队列退出，请在主窗点全部停止。";}
    }
}
