using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly Button automate=Button("确认名单内自制作品发布权，自动投稿 1 条");
    readonly CheckBox freshOnly=new(){Content="只用新下载并核验的成片，暂不补本地原片",IsChecked=false,Margin=new Thickness(4,6,4,6)};
    readonly TextBlock automaticHint=Note("单次模式限当前账号 1 条、4 小时。按 Bangumi 名单和账号目录排片。");
    readonly Expander singleOptions=new(){Header="单次自动投稿 · 最多 1 条",Margin=new Thickness(6,9,6,0)};
    readonly DispatcherTimer localScan=new(){Interval=TimeSpan.FromMinutes(2)};
    NativeAutoSlot? slot;
    DateTimeOffset lastCheck;
    DateTimeOffset? nextAfterReceipt;
    DateTimeOffset? retryDirectoryAt;
    DateTimeOffset? nextRemovalBatch,nextRemovalSnapshot,nextPartSnapshot;
    DateTimeOffset? postingFrequencyUntil;
    DateTimeOffset? preuploadUntil;
    static string PreuploadLabel(DateTimeOffset until)=>$"申请上传地址返回 HTTP 406，{until.ToLocalTime():MM-dd HH:mm:ss} 后再申请。下载、出片和回查继续。";
    int directoryFailures;
    int transferFailures;
    int deferredTransferEpisode;
    sealed class ReadDeferredException:Exception {}
    long quotaOwner;
    DateTimeOffset? quotaUntil;
    DateTimeOffset? CurrentQuota=>CurrentUid==quotaOwner&&quotaUntil>DateTimeOffset.UtcNow?quotaUntil:null;
    static string QuotaLabel(DateTimeOffset until)=>$"投稿额度已满 · {until.ToLocalTime():MM-dd HH:mm:ss} 后重新核对";
    static string FrequencyHoldLabel(DateTimeOffset until)=>$"平台返回投稿频率限制；仅暂停投稿，{until.ToLocalTime():MM-dd HH:mm:ss} 后自动复查。下载、出片和回执/合集核对继续运行。待核稿件不会自动重投。";
    void MarkQuota(long uid,DateTimeOffset? until){quotaOwner=uid;quotaUntil=until;}
    void RememberPostingLimit(Store db,long uid,Exception problem){
        var now=DateTimeOffset.UtcNow;
        if(NativeCreator.DailyQuotaReached(problem))MarkQuota(uid,db.StartUploadQuota(uid,now,problem));
        else if(NativeCreator.SubmissionFrequencyRestricted(problem))
            postingFrequencyUntil=db.StartSubmissionFrequencyHold(uid,now);
        else if(problem is UploadQuotaWaitException wait&&wait.Uid==uid)MarkQuota(uid,wait.Until);
    }
    internal static bool IsPostingOnlyLimit(Exception ex)=>!NativeCreator.NeedsLogin(ex)&&
        (NativeCreator.DailyQuotaReached(ex)||NativeCreator.SubmissionFrequencyRestricted(ex));

    bool HoldPostingOnly(NativeAutoSlot permit,NativeIdentity owner,Exception problem){
        if(!permit.Continuous||slot!=permit||client?.Account!=owner||!IsPostingOnlyLimit(problem))return false;
        try{
            using var db=new Store(RuntimePaths.Database);
            RememberPostingLimit(db,owner.Uid,problem);
            if(NativeCreator.DailyQuotaReached(problem)&&quotaOwner==owner.Uid&&quotaUntil is {} due)WaitForQuota(permit,owner,due);
            else if(postingFrequencyUntil is {} until){
                CancelParallelEdit();
                permit.DeferFrequency(db,owner.Uid,DateTimeOffset.UtcNow);
                autoState="waiting";
                var next=DateTimeOffset.UtcNow.AddMinutes(5);
                if(nextAfterReceipt==null||nextAfterReceipt>next)nextAfterReceipt=next;
                automaticHint.Text=status.Text=flowHint.Text=FrequencyHoldLabel(until);
                BeginParallelReview(permit,owner,null);
            }else return false;
            RecordIssue(problem,true);
            return true;
        }catch(Exception error)when(error is not OutOfMemoryException){
            // Failure to persist a real restriction cannot silently reopen
            // submissions. The caller falls back to the original stop handler.
            return false;
        }
    }
    void WaitForQuota(NativeAutoSlot permit,NativeIdentity owner,DateTimeOffset until){
        MarkQuota(owner.Uid,until);
        CancelParallelEdit();
        if(!permit.Continuous){Disarm("held",QuotaLabel(until));status.Text=automaticHint.Text;return;}
        autoState="waiting";
        var poll=DateTimeOffset.UtcNow.AddMinutes(5);
        nextAfterReceipt=until<poll?until:poll;
        automaticHint.Text=status.Text=flowHint.Text=QuotaLabel(until)+" · 保留下载、出片和回查，届时先核对账号与回执。";
        BeginParallelReview(permit,owner,null);
    }
    // DeferTransfer has already matched the exact claim and preserved any
    // unsent reservation. Never infer this from an arbitrary request timeout.
    internal static bool HoldInterruptedMedia(NativeAutoSlot permit,CreatorQueueItem candidate,
        PreSubmitInterruption failure,DateTimeOffset now){
        if(failure.InnerException is not NativeTransferException {MediaSessionInterrupted:true})return false;
        permit.HoldEpisode(candidate.Collection,candidate.Episode,now.AddMinutes(5));
        return true;
    }
    int receiptCount;
    string autoState="idle";
    bool controlling;
    internal static DateTimeOffset? NextReadDeadline(DateTimeOffset? receipt,DateTimeOffset? retry,
        DateTimeOffset? batch,DateTimeOffset? snapshot,DateTimeOffset? part=null,DateTimeOffset? priority=null,DateTimeOffset? localRetry=null){
        // An interrupted read owns the retry deadline. Deletion checks may
        // wake an idle workflow, never shorten a directory/network backoff.
        if(retry!=null)return receipt>retry?receipt:retry;
        if(batch!=null&&(receipt==null||batch<receipt))receipt=batch;
        if(snapshot!=null&&(receipt==null||snapshot<receipt))receipt=snapshot;
        if(part!=null&&(receipt==null||part<receipt))receipt=part;
        if(priority!=null&&(receipt==null||priority<receipt))receipt=priority;
        if(localRetry!=null&&(receipt==null||localRetry<receipt))receipt=localRetry;
        return receipt;
    }
    DateTimeOffset? PriorityRecheck=>slot is {Continuous:true} grant&&ReferenceEquals(queue.Scope,grant)
        &&grant.PriorityTurn.Active?queue.PriorityRecheckAt:null;
    DateTimeOffset? PriorityLocalRetry=>slot is {Continuous:true} grant&&ReferenceEquals(queue.Scope,grant)
        &&grant.PriorityTurn.Active?queue.PriorityLocalRetryAt:null;
    DateTimeOffset? NextReadAt=>NextReadDeadline(nextAfterReceipt,ReadBarrier,nextRemovalBatch,nextRemovalSnapshot,
        nextPartSnapshot,PriorityRecheck,PriorityLocalRetry);
    internal static string PriorityRecheckLabel(DateTimeOffset due,DateTimeOffset now)=>due>now
        ?$"优先稿件暂未提交 · 平台预上传返回 406 · {due.ToLocalTime():MM-dd HH:mm:ss} 后核对原稿和断点，保留上传顺序。"
        :"优先稿件已到复核时间，正在核对账号目录和断点，确认未提交后再接续。";
    // Wake the dispatcher after a confirmed pre-submit refusal. It alone can
    // refresh the directory and bring the current priority turn up to date.
    void ScheduleUnsubmittedCheck(NativeAutoSlot grant,NativePost? post,DateTimeOffset due){
        if(grant!=slot||!grant.Continuous||post is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||
           due<=post.Updated||post.Uid!=client?.Account?.Uid)return;
        if(nextPartSnapshot==null||due<nextPartSnapshot)nextPartSnapshot=due;
        priorityReadClock?.Wake();
        if(grant.PriorityTurn.Order.Rank(post.Collection,post.Episode)==int.MaxValue)return;
        fullReadRequired=renderReady=true;
    }
    void ScheduleDirectoryRetry(DateTimeOffset due){
        if(!localScan.IsEnabled)return;
        if(retryRankingAt!=null&&NextReadAt is {} barrier&&barrier>due)due=barrier;
        if(renderReady&&ReadBarrier==null&&due>DateTimeOffset.UtcNow.AddSeconds(1))
            due=DateTimeOffset.UtcNow.AddSeconds(1);
        localScan.Stop();
        var delay=due-DateTimeOffset.UtcNow;
        localScan.Interval=delay>TimeSpan.FromMinutes(30)?TimeSpan.FromMinutes(30):
            delay>TimeSpan.Zero?delay+TimeSpan.FromMilliseconds(150):TimeSpan.FromMilliseconds(500);
        localScan.Start();
    }
    void AddAutomation(StackPanel panel){
        IdentityChanged+=_=>observedPostingLimits=null;
        queue.PrepareLocal.Click+=async(_,_)=>{
            if(closed||running!=null||slot!=null||controlling||client?.Account is not {} user||queue.NextLocal is not {} task)return;
            await Run(ct=>PrepareLibraryItem(task,null,user,ct));
        };
        singleOptions.Content=new StackPanel{Children={freshOnly,automate,automaticHint}};
        panel.Children.Add(singleOptions);
        automate.Click+=async(_,_)=>{
            if(slot!=null){CancelAutomation();return;}
            if(closed||running!=null||ManualTransferBlock!=null||client?.Account==null||client.Directory==null||
                rights.SelectedIndex!=0||CreatorProfile.Paused)return;
            try{
                using var db=new Store(RuntimePaths.Database);
                slot=NativeAutoSlot.Arm(db,client.Account.Uid,tid.SelectedItem as NativeCategory,
                    freshOnly.IsChecked==true,DateTimeOffset.UtcNow);
                automaticHint.Text=$"已开启 · {slot.Count} 部 · 仅当前账号，正在核对成片。";
                localScan.Start();
            }catch{automaticHint.Text="未能锁定可投稿名单，请检查暂停项和三项开关。";return;}
            await CheckLocal(true);
        };
        localScan.Tick+=async(_,_)=>{
            localScan.Interval=TimeSpan.FromMinutes(2);
            if(slot==null){localScan.Stop();return;}
            if(renderReady&&running==null&&!controlling&&ReadBarrier==null){
                renderReady=false;
                await CheckLocal(true);
                return;
            }
            if(NextReadAt is {} due&&(running!=null||controlling||due>DateTimeOffset.UtcNow)){
                ScheduleDirectoryRetry(due>DateTimeOffset.UtcNow?due:DateTimeOffset.UtcNow.AddSeconds(2));
                return;
            }
            if(running==null&&!controlling)await CheckLocal(true);
        };
    }
    void AutoControls(){
        bool enabled=slot!=null;
        bool live=slot is {Continuous:true};
        bool requested=startRequested;
        var singleVisibility=live?Visibility.Collapsed:Visibility.Visible;
        if(singleOptions.Visibility!=singleVisibility)singleOptions.Visibility=singleVisibility;
        var submitVisibility=live?Visibility.Collapsed:Visibility.Visible;
        if(submit.Visibility!=submitVisibility)submit.Visibility=submitVisibility;
        var cancelVisibility=live||waitingForFlow?Visibility.Collapsed:Visibility.Visible;
        if(cancel.Visibility!=cancelVisibility)cancel.Visibility=cancelVisibility;
        if(enabled&&!live)singleOptions.IsExpanded=true;
        reviewBindings.IsEnabled=!closed&&!enabled&&!waitingForFlow&&running==null&&!controlling;
        var flowContent=live?"停止 Bangumi 全流程":waitingForFlow?"取消启动":requested?"全流程启动中…":"启动 Bangumi 全流程…";
        if(!String.Equals(flow.Content as string,flowContent,StringComparison.Ordinal))flow.Content=flowContent;
        var flowEnabled=!closed&&flowOwner!=null&&!requested&&(live||waitingForFlow||!enabled&&running==null&&!controlling&&
            client?.Account!=null&&client.Directory!=null&&rights.SelectedIndex==0&&!CreatorProfile.Paused);
        if(flow.IsEnabled!=flowEnabled)flow.IsEnabled=flowEnabled;
        CreatorVisual.SetAction(flow,flowEnabled,live||waitingForFlow);
        var stripBackground=autoState=="held"?CreatorVisual.DangerSurface:live?CreatorVisual.SuccessSurface:CreatorVisual.AccentSurface;
        if(!ReferenceEquals(flowStrip.Background,stripBackground))flowStrip.Background=stripBackground;
        var hintForeground=autoState=="held"?CreatorVisual.Danger:live?CreatorVisual.Success:CreatorVisual.Ink;
        if(!ReferenceEquals(flowHint.Foreground,hintForeground))flowHint.Foreground=hintForeground;
        if(!waitingForFlow&&!requested)flowHint.Text=autoState=="idle"&&!enabled?
            (client?.Account==null?"核对账号并同步后可启动全流程。可先查看尚未绑定 Bangumi 的名单。":FlowSteps):
            automaticHint.Text;
        var automateContent=enabled&&!live?"取消本次自动投稿":"确认名单内自制作品发布权，自动投稿 1 条";
        if(!String.Equals(automate.Content as string,automateContent,StringComparison.Ordinal))automate.Content=automateContent;
        var automateEnabled=!closed&&!live&&!waitingForFlow&&ManualTransferBlock==null&&(enabled||running==null&&!controlling&&client?.Account!=null&&
            client.Directory!=null&&rights.SelectedIndex==0&&!CreatorProfile.Paused);
        if(automate.IsEnabled!=automateEnabled)automate.IsEnabled=automateEnabled;
        var freshOnlyEnabled=!enabled&&running==null&&!controlling&&!waitingForFlow;
        if(freshOnly.IsEnabled!=freshOnlyEnabled)freshOnly.IsEnabled=freshOnlyEnabled;
        if(enabled||controlling||waitingForFlow){
            media.IsEnabled=rights.IsEnabled=origin.IsEnabled=tid.IsEnabled=submit.IsEnabled=false;
            queue.IsEnabled=true;queue.ConfigurationLocked=true;queue.UpdateLiveControls();
            covers.IsEnabled=follow.IsEnabled=newSeason.IsEnabled=leave.IsEnabled=remember.IsEnabled=forget.IsEnabled=false;
            cancel.IsEnabled=true;
        }
        if(enabled||controlling||waitingForFlow)sync.IsEnabled=false;
    }
    void Disarm(string state,string message){
        RevokeInterruptedFlow();
        workerRender=null;renderReady=false;
        CancelParallelReview();
        CancelParallelEdit();
        CancelParallelSeries();
        parallelEditResult="";
        ResetFocusedReviews();
        startRequested=startRequestedByControl=false;
        if(slot is {Continuous:true}){
            // A timer may keep observing the account. Explicitly withdraw this run's
            // authority to write seasons, keeping separate one-off receipts intact.
            standaloneOnly=true;
            if(followBeforeFlow is {} previous)follow.IsChecked=previous;
            followBeforeFlow=null;
            follow.Content="仅为本次登录的单独投稿自动回查、入集和排序";
        }
        slot?.Cancel();slot=null;queue.Scope=null;localScan.Stop();autoState=state;
        localScan.Interval=TimeSpan.FromMinutes(2);
        ClearRankingRetry();
        nextAfterReceipt=null;retryDirectoryAt=null;directoryFailures=transferFailures=deferredTransferEpisode=0;
        nextRemovalBatch=nextRemovalSnapshot=nextPartSnapshot=null;
        postingFrequencyUntil=preuploadUntil=null;
        observedPostingLimits=null;
        ClearRecoveryGrant();
        ReleaseFlow();
        automaticHint.Text=message;
    }
    void CancelAutomation()=>StopAutomaticRun("本次自动任务已取消，已提交的稿件不会撤回。");
    bool uploadScopePaused;
    const string UploadOnlyPause="已暂停新投稿。下载、出片、回查和合集整理继续。";
    internal bool ChangePostingScope(bool pause){
        observedPostingLimits=null;
        uploadScopePaused=pause;
        if(pause)RevokeInterruptedFlow();
        if(slot is not {Continuous:true}||closed)return false;
        if(pause){
            CancelParallelEdit();
            CancelParallelSeries();
            if(autoState!="transferring")status.Text=automaticHint.Text=flowHint.Text=UploadOnlyPause;
        }else{
            status.Text=automaticHint.Text=flowHint.Text="已恢复投稿，正在核对下一集。";
            renderReady=true;
            ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
        }
        Controls();
        return true;
    }
    bool WaitForPostingScope(Store db,NativeAutoSlot permit,NativeIdentity owner){
        if(!permit.Continuous)return false;
        uploadScopePaused=db.ManualUploadPaused();
        if(!uploadScopePaused)return false;
        if(!permit.SameWorkflow(db,owner.Uid,DateTimeOffset.UtcNow))throw new InvalidDataException("账号或名单已变化，已停止。");
        autoState="waiting";
        status.Text=automaticHint.Text=flowHint.Text=UploadOnlyPause;
        var due=DateTimeOffset.UtcNow.AddSeconds(30);
        if(nextAfterReceipt==null||nextAfterReceipt>due)nextAfterReceipt=due;
        return true;
    }
    internal bool CancelForScopePause(string message,string show=""){
        RevokeInterruptedFlow();
        if(closed||slot==null&&!waitingForFlow&&autoState!="transferring")return false;
        if(show.Length>0){
            if(slot is {} grant&&!grant.Approved.Any(x=>x.Show==show)&&!grant.ApprovedSingleSplits.Any(x=>x.Show==show))return false;
            if(slot==null&&!waitingForFlow&&queue.Current?.Fresh is {} proof&&proof.ShowId!=show)return false;
        }
        StopAutomaticRun(message);
        return true;
    }
    void StopAutomaticRun(string message){
        waitingForFlow=false;
        if(slot!=null||controlling||autoState=="transferring")running?.Cancel();
        Disarm("cancelled",message);
        status.Text=message;
        Controls();
    }
    Task CheckLocal(bool publish,bool forceRefresh=false)=>ScanQueue(publish,forceRefresh,false);
    async Task ScanQueue(bool publish,bool forceRefresh,bool starting){
        if(closed||running!=null||controlling||client?.Account==null)return;
        if(VerificationPending){KeepVerificationWait();return;}
        if(publish&&slot==null)return;
        if(publish&&AwaitRankingRead())return;
        // Only an interrupted read-only sync can request recovery. Never infer a
        // retry from a missing directory after a write or from a restored login.
        bool resync=publish&&slot is {Continuous:true}&&retryDirectoryAt!=null&&autoState=="waiting";
        if(client.Directory==null&&!resync)return;
        bool postingHeld=false;
        if(publish&&slot is {Continuous:true} holdPermit&&client.Account is {} holdOwner){
            var now=DateTimeOffset.UtcNow;
            try{
                using var holdDb=new Store(RuntimePaths.Database);
                if(retryRankingAt!=null&&!holdPermit.SameWorkflow(holdDb,holdOwner.Uid,now)){
                    Disarm("held","准备任务或名单授权已变化，已取消排片复查。");Controls();return;
                }
                postingHeld=holdDb.PostingHoldActive(holdOwner.Uid,now);
            }catch(Exception error)when(error is IOException or Microsoft.Data.Sqlite.SqliteException or
                                       InvalidDataException or UnauthorizedAccessException){
                if(LocalReadContention.IsTemporary(error)&&DeferRankingRead(holdPermit,holdOwner,"本机投稿状态正被占用"))return;
                Disarm("held","无法核实本机投稿限制，已停止领取。请检查本机记录。");
                Controls();
                return;
            }
            // A preparation pass may see a new durable limit before the
            // submission branch runs. Discard only the monitoring snapshot.
            if(observedPostingLimits is {} view&&
               (view.Quota>now||view.Frequency>now||view.Preupload>now||view.UploadPaused)!=postingHeld)
                observedPostingLimits=null;
            // An expired gate needs a fresh account and membership snapshot
            // before the posting lane may use a cached queue again.
            if(!postingHeld&&(preuploadUntil<=now||postingFrequencyUntil<=now||quotaOwner==holdOwner.Uid&&quotaUntil<=now)){
                fullReadRequired=true;
                postingFrequencyUntil=preuploadUntil=null;
            }
        }
        // Receipt polling and platform frequency holds fence account reads and
        // final submission only. They must not stop the independent local
        // download/GPU preparation pipeline. TryAutoSubmit applies the final
        // posting gate after local preparation; returning here leaves every
        // frequency-limited original stuck in waitingRender.

        if(CreatorProfile.Paused){Disarm("held","平台要求暂停，不继续自动投稿。");Controls();return;}
        // An interrupted read-only directory refresh has two independent
        // deadlines: the local retry backoff and any already scheduled receipt
        // check. A forced/local scan must not bypass the later deadline.
        if(resync&&NextReadAt is {} nextRead&&DateTimeOffset.UtcNow<nextRead)return;
        controlling=true;lastCheck=DateTimeOffset.UtcNow;
        autoState=publish?"checking":"preparing";
        var original=publish?slot:null;
        var before=client.Account;
        bool entered=false;
        try{
            await Run(async ct=>{
                entered=true;
                var expected=slot;
                var active=client!;
                if(active.Account is not {} owner){
                    Disarm("held","目录不完整，请重新同步。");return;
                }
                var data=active.Directory;
                var age=data==null?TimeSpan.MaxValue:DateTimeOffset.UtcNow-data.Captured;
                queue.Scope=expected;
                if(publish&&expected is {Continuous:true}&&(nextRemovalSnapshot<=DateTimeOffset.UtcNow||nextPartSnapshot<=DateTimeOffset.UtcNow||
                   PriorityRecheck<=DateTimeOffset.UtcNow))
                    fullReadRequired=true;
                // The complete snapshot has a bounded lifetime. Normal handoffs
                // consume only focused reads and never reset its age.
                if(publish&&expected is {Continuous:true} grant&&!resync&&data!=null&&
                   age>=TimeSpan.Zero&&age<FullRefreshAge&&!fullReadRequired&&
                   (!forceRefresh||starting&&CanStartFromSnapshot(active,owner,grant,data))){
                    if(starting||nextRemovalBatch<=DateTimeOffset.UtcNow){
                        CheckTargetScope(active,owner,grant,ct);
                        using var reviewStore=new Store(RuntimePaths.Database);
                        var batch=await reviewStore.RecoverDeletedReceiptsAsync(active,owner.Uid,data,grant,ct);
                        ct.ThrowIfCancellationRequested();
                        if(closed||active!=client||active.Account!=owner||slot!=grant||!ReferenceEquals(active.Directory,data))return;
                        CheckTargetScope(active,owner,grant,ct);
                        TrackRemovalChecks(batch);
                        if(batch.Released>0){
                            reviewStore.ObserveReviews(owner.Uid,data);
                            grant.DropStoppedShows(reviewStore,owner.Uid,DateTimeOffset.UtcNow);
                            reviewStore.IndexPublished(this,owner.Uid,data);
                            UpdateReviews(reviewStore,owner.Uid);
                            ShowData();
                            UpdateJournal();
                            repairPlan.Reset();
                            var localRepairs=await RepairPlanAsync(owner.Uid,data,ct);
                            ct.ThrowIfCancellationRequested();
                            if(closed||active!=client||active.Account!=owner||slot!=grant||!ReferenceEquals(active.Directory,data))return;
                            reviewStore.IndexRepairPlan(this,owner.Uid,data,localRepairs);
                        }
                    }
                    if(!await ContinueWithTargets(active,owner,grant,data,ct,starting))return;
                    data=active.Directory;
                }
                else if(publish&&expected!=null&&(resync||forceRefresh||fullReadRequired||
                    nextAfterReceipt is {} receiptDue&&!postingHeld&&DateTimeOffset.UtcNow>=receiptDue||age>=timer.Interval)){
                    using(var db=new Store(RuntimePaths.Database)){
                        if(!expected.SameWorkflow(db,owner.Uid,DateTimeOffset.UtcNow)||
                           resync&&(rights.SelectedIndex!=0||follow.IsChecked!=true||flowOwner?.PreparingFlow!=true)){
                            Disarm("held","本次授权已过期或名单已变更。");return;
                        }
                    }
                    await RefreshDirectory(ct,true,starting);
                    if(slot==expected&&autoState=="checking")autoState="waiting";
                    return;
                }
                if(data==null||age>TimeSpan.FromMinutes(40)){
                    Disarm("held","目录过期，请同步核实后再开启。");return;
                }
                status.Text="正在核对排片和成片指纹…";
                step=new("重新核对本机排片");
                await queue.UseDirectory(data,owner.Uid);
                await inspection;
                ct.ThrowIfCancellationRequested();
                if(closed||active!=client||active.Directory!=data||expected!=slot)return;
                if(publish)await TryAutoSubmit(ct);
                else{autoState="prepared";status.Text="已重新核对本机排片，没有提交。";}
            });
            if(!entered&&original!=null&&before!=null)DeferRankingRead(original,before,"另一工作台正在核对账号");
        }finally{
            controlling=false;
            if(autoState is "preparing" or "checking")Disarm("held","核对未完成，未继续自动操作。");
            Controls();
        }
    }
    async Task TryAutoSubmit(CancellationToken ct){
        if(slot is not {} permit||client?.Account is not {} account)return;
        ct.ThrowIfCancellationRequested();
        CreatorQueueItem? claimed=null;
        PreparedSeriesParts? preparedParts=null;
        step=new("核对自动投稿名单与优先级");
        try{
            if(permit.Continuous&&queue.RankingFailed&&queue.RankingReadIssue.Length>0&&
               DeferRankingRead(permit,account,queue.RankingReadIssue))return;
            if(retryRankingAt!=null){
                if(AwaitRankingRead())return;
                if(queue.RankingFailed||!ReferenceEquals(queue.Scope,permit)||!queue.WorkflowSnapshot.AccountSynchronized){
                    Disarm("held","本次排片复查未能核实完整计划，暂不领取。");return;
                }
                ClearRankingRetry();
            }
            bool postingHeld=false;
            if(permit.Continuous){
                try{
                    using var holds=new Store(RuntimePaths.Database);
                    postingHeld=holds.PostingHoldActive(account.Uid,DateTimeOffset.UtcNow);
                }catch(Exception error)when(LocalReadContention.IsTemporary(error)&&!ct.IsCancellationRequested){
                    if(DeferRankingRead(permit,account,"本机投稿状态正被占用"))return;
                    throw;
                }
            }
            // Collection membership repair is an independent remote side task.
            // It must not hold the upload scheduler at `checking`: a completed
            // local render is eligible for transfer while a different collection
            // is being read back or reordered. The guarded reconcile method still
            // serializes its own writes and records failures for the next pass.
            if(permit.Continuous&&client.Directory is {} membershipData){
                _ = ReconcileMembershipInBackground(client,account,permit,membershipData,ct);
                _ = CheckHistoricalArchive(client,account,permit,membershipData,ct);
                _ = CheckLockedArchives(client,account,permit,membershipData);
            }
            if(!permit.Continuous&&permit.IncludesLocal&&queue.NextLocal is {} local&&
                !ParallelReviewRunning&&
                ShouldPrepareLocal(queue.Priority,local.Kind,queue.Current==null?null:queue.CurrentKind,postingHeld)&&
                (postingHeld||!permit.Continuous||queue.Priority!=PriorityMode.Repairs)){
                await PrepareLibraryItem(local,permit,account,ct);
            }
            step=new("核对补档、修订和待建合集");
            if(permit.Continuous){
                var preparing=queue.Current;
                try{
                    if(!await PrepareNext(permit,account,ct))return;
                }catch(InvalidDataException ex)when(!ct.IsCancellationRequested&&permit==slot&&
                    client?.Account==account&&!CreatorProfile.Paused&&preparing is {} current&&ReferenceEquals(current,queue.Current)&&
                    IsEpisodeScopedPublishValidation(ex)){
                    using var deferred=new Store(RuntimePaths.Database);
                    permit.DeferPreparation(deferred,account.Uid,current,DateTimeOffset.UtcNow,TimeSpan.FromMinutes(10));
                    autoState="waiting";
                    step=new("当前集排片资料核对失败，转待复核",current.Fresh?.Subject??0,current.Episode);
                    RecordIssue(ex,true);
                    var retry=DateTimeOffset.UtcNow.AddMinutes(10);
                    Handoff($"{current.Title} · 当前集排片资料核对失败，已转待复核；{retry.ToLocalTime():HH:mm:ss} 后仅重试本集，其他任务继续。");
                    reviewNote.Text=automaticHint.Text;
                    return;
                }
            }
            // Daily quota blocks only the final posting step. Keep local intake,
            // GPU rendering, review revisions and membership reconciliation live.
            using(var before=new Store(RuntimePaths.Database)){
                if(WaitForPostingScope(before,permit,account))return;
                if(before.UploadQuotaUntil(account.Uid,DateTimeOffset.UtcNow) is {} due){
                    if(!permit.SameScope(before,account.Uid,DateTimeOffset.UtcNow))throw new InvalidDataException("投稿范围已变化，已停止。");
                    MarkQuota(account.Uid,due);
                    WaitForQuota(permit,account,due);
                    return;
                }
                MarkQuota(account.Uid,null);
            }
            // A frequency refusal fences only further submissions. Keep the
            // preparation queue and receipt/membership reconciliation alive.
            // The platform's code 137022 is not a confirmed daily quota and
            // must never create the 24-hour quota gate or retry the pending item.
            if(permit.Continuous){
                using(var frequency=new Store(RuntimePaths.Database)){
                    preuploadUntil=frequency.PreuploadUntil(account.Uid,DateTimeOffset.UtcNow);
                    if(preuploadUntil is {} due){
                        autoState="waiting";
                        var retry=DateTimeOffset.UtcNow.AddMinutes(5);
                        if(due<retry)retry=due;
                        if(nextAfterReceipt==null||nextAfterReceipt>retry)nextAfterReceipt=retry;
                        status.Text=automaticHint.Text=flowHint.Text=PreuploadLabel(due);
                        return;
                    }
                    var until=frequency.SubmissionFrequencyUntil(account.Uid,DateTimeOffset.UtcNow);
                    if(until is {} activeUntil){
                        postingFrequencyUntil=activeUntil;
                        autoState="waiting";
                        var retry=DateTimeOffset.UtcNow.AddMinutes(5);
                        if(activeUntil<retry)retry=activeUntil;
                        if(nextAfterReceipt is null||nextAfterReceipt>retry)nextAfterReceipt=retry;
                        status.Text=automaticHint.Text=flowHint.Text=FrequencyHoldLabel(activeUntil);
                        return;
                    }
                    postingFrequencyUntil=null;
                }
            }
            // The next row can be re-ordered while a previous inspection is
            // awaiting disk I/O. Only use the latest row's completed inspection.
            while(!inspection.IsCompletedSuccessfully){
                await inspection;
                ct.ThrowIfCancellationRequested();
                if(closed||slot!=permit||client?.Account!=account)return;
            }
            step=new("核对投稿资格和分区",queue.Current?.Fresh?.Subject??0,queue.Current?.Episode??0);
            using(var db=new Store(RuntimePaths.Database)){
                if(WaitForPostingScope(db,permit,account))return;
                if(!permit.SameScope(db,account.Uid,DateTimeOffset.UtcNow)||CreatorProfile.Paused||rights.SelectedIndex!=0){
                    Disarm("held","权限、账号、有效期或队列已变化，自动投稿已停止。");return;
                }
                if(queue.RankingFailed){Disarm("held","排片失败，请核对原因。");return;}
                if(permit.Continuous){
                    if(queue.ReadySeries is {} ready)TryStartParallelSeries(permit,account,ready);
                    if(queue.Current is {} proposed&&WaitForTransferSlot(queue.IsMultipartCandidate(proposed),
                        queue.ReadMultipartMode(db,account.Uid)))return;
                    // A second prepared episode can use the foreground transfer while
                    // the first owns the split lane. Commits remain serialized.
                    if(queue.Current is {} chosen&&queue.SeriesRequest(chosen)!=null&&
                       !UseSecondSeriesLane(permit,chosen,parallelSeries?.Transfer)){
                        autoState="waiting";
                        if(parallelSeries!=null){
                            automaticHint.Text=flowHint.Text=status.Text=ParallelSeriesLabel;
                            var due=DateTimeOffset.UtcNow.AddSeconds(15);
                            if(nextAfterReceipt==null||nextAfterReceipt>due)nextAfterReceipt=due;
                        }else Handoff("分 P 名单或准备结果变动，重新核对本集。");
                        return;
                    }
                }
                if(queue.Current is not {} item){
                    autoState="waiting";
                    if(permit.Continuous&&(membershipAuditOutstanding||db.NativePosts(account.Uid).Any(p=>p.Aid>0&&permit.CoversEpisode(p.Collection,p.Episode)&&
                        p.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")))
                        nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(30);
                    if(ParallelReviewRunning){
                        status.Text=automaticHint.Text="修订成片正在后台制作，完成后按优先级重新排片。";
                        return;
                    }
                    if(parallelSeries!=null){
                        automaticHint.Text=flowHint.Text=status.Text=ParallelSeriesLabel;
                        var due=DateTimeOffset.UtcNow.AddSeconds(15);
                        if(nextAfterReceipt==null||nextAfterReceipt>due)nextAfterReceipt=due;
                        return;
                    }
                    if(PriorityLocalRetry is {} localRetry&&!(PriorityRecheck<=localRetry)){
                        status.Text=automaticHint.Text=flowHint.Text=$"优先稿件传输中断 · {localRetry.ToLocalTime():HH:mm:ss} 后重新排片，已合并的分段将逐项核实。";
                        return;
                    }
                    if(PriorityRecheck is {} recheck){
                        status.Text=automaticHint.Text=flowHint.Text=PriorityRecheckLabel(recheck,DateTimeOffset.UtcNow);
                        return;
                    }
                    if(permit.Continuous&&queue.WholePriorityWait is {Length:>0} wait){
                        status.Text=automaticHint.Text=flowHint.Text=wait;
                        return;
                    }
                    automaticHint.Text=$"正在等待可投成片 · {ScopeLabel(permit)} · 已受理 {permit.Accepted} 条 · 每 2 分钟核对本机队列。";
                    status.Text="暂无匹配的已核验成片，继续等待。";return;
                }
                var category=tid.SelectedItem as NativeCategory;
                if(permit.Continuous&&client.Directory is {} snapshot&&DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40)){
                    fullReadRequired=true;
                    Handoff("本轮目录已过期，先重新核对账号和合集，未领取投稿。");
                    return;
                }
                var reason=client.WorkflowSubmissionBlock(permit,item,category,media.Verified(item),out var episodeOnly);
                if(reason!=null&&episodeOnly&&permit.Continuous){
                    // No upload or persistent claim has occurred. Exclude this
                    // episode before selecting again, leaving all other lanes alive.
                    permit.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(5));
                    step=new("单集投稿条件变化",item.Fresh?.Subject??0,item.Episode);
                    RecordIssue(new InvalidDataException(reason),true);
                    Handoff($"{item.Title} · {reason} 5 分钟后重查本集，其他任务继续。");
                    return;
                }
                if(reason!=null||category==null){Disarm("held",reason??"分区不明确。");return;}
                if(permit.Continuous&&item.Fresh!=null&&item.Fresh.Local?.HeldSplit==null){
                    var projected=queue.SeriesRequest(item);
                    SeriesPartRequest? live;
                    try{live=SeriesPartRequest.For(db,account.Uid,item);}
                    catch(InvalidDataException ex){
                        permit.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
                        RecordIssue(ex,true);
                        Handoff("分 P 名单绑定已变化，暂缓本集，其他任务继续。");
                        return;
                    }
                    if(projected!=null||live!=null){
                        bool valid=false;
                        if(live!=null&&projected!=null&&live.Same(projected)&&live.Allowed(db,permit)&&
                            permit.PreparedSeries.Take(live) is {} batch){
                            preparedParts=batch;
                            step=new("领取前核验预制分 P",item.Fresh.Subject,item.Episode);
                            try{
                                valid=await Task.Run(async ()=>{
                                    using var read=new Store(RuntimePaths.Database);
                                    return await batch.VerifyAsync(read,live,ct).ConfigureAwait(false);
                                },ct);
                            }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){RecordIssue(ex,true);}
                        }
                        ct.ThrowIfCancellationRequested();
                        if(closed||slot!=permit||!ReferenceEquals(client?.Account,account))return;
                        if(!valid||live==null||!ReferenceEquals(queue.Current,item)||!live.Allowed(db,permit)||
                           preparedParts?.Current(db)!=true||CreatorProfile.Paused||flowOwner?.PreparingFlow!=true||
                           rights.SelectedIndex!=0||(tid.SelectedItem as NativeCategory)!=category||
                           media.Verified(item)!=item.Fresh.Digest){
                            Handoff("分 P 原片、授权或队列已变化，重新排片，未领取。");
                            return;
                        }
                        if(db.PostingHoldActive(account.Uid,DateTimeOffset.UtcNow)){
                            if(permit.PreparedSeries.Offer(preparedParts))preparedParts=null;
                            Handoff("已保留预制分 P，等待投稿限制复查。");
                            return;
                        }
                    }
                }
                if(permit.Continuous&&!permit.AllowsNewUpload(account.Uid,client.Directory,item)){
                    Handoff("优先顺序已变化，正在核对本轮下一集。");
                    return;
                }
                if(permit.Continuous){
                    // A render, a 406 or a user change can arrive during
                    // batch verification. Check again before taking the row.
                    bool multipart=preparedParts!=null||queue.IsMultipartCandidate(item)||
                        item.Fresh!=null&&db.SeriesSplitFor(account.Uid,item)!=null;
                    bool exclusive=queue.ReadMultipartMode(db,account.Uid);
                    if(WaitForTransferSlot(multipart,exclusive)){
                        if(preparedParts!=null&&permit.PreparedSeries.Offer(preparedParts))preparedParts=null;
                        return;
                    }
                    foregroundMultipart=multipart;
                    foregroundExclusive=multipart&&exclusive;
                }
                queue.SetClaimedItem(item);
                claimed=item;
                if(item.HistoricalCandidate!=null){
                    await SubmitHistoricalRepair(client,account,permit,item,ct);
                    return;
                }
                if(permit.Continuous&&item.Revision!=null&&await TryOriginalEdit(client,account,permit,item,ct))return;
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(queue.Current,item)||slot!=permit||client?.Account!=account){
                    autoState="waiting";
                    return;
                }
                permit.Take(db,account.Uid,item,category,DateTimeOffset.UtcNow);
            }
            if(permit.Continuous){
                autoState="transferring";
                automaticHint.Text=$"正在处理第 {queue.Current!.Episode} 话 · 本次已受理 {permit.Accepted} 条 · 完成后接续下一条。";
                flowHint.Text=automaticHint.Text;
                var candidate=claimed;
                NativePost receipt;
                try{receipt=await UploadPrepared(ct,preparedParts);}
                catch(PreSubmitInterruption failure)when(!ct.IsCancellationRequested&&permit==slot&&
                    client?.Account==account&&account.Uid==failure.Uid&&!CreatorProfile.Paused){
                    using var deferred=new Store(RuntimePaths.Database);
                    var interruptedAt=DateTimeOffset.UtcNow;
                    permit.DeferTransfer(deferred,account.Uid,candidate,failure,interruptedAt);
                    step=new(failure.RequiresDirectoryRefresh?"提交前目录有变动":"投稿前传输中断",failure.Subject,candidate.Episode);
                    RecordIssue(failure.InnerException!,true);
                    if(HoldInterruptedMedia(permit,candidate,failure,interruptedAt)){
                        fullReadRequired=true;
                        Handoff($"{candidate.Title} · 本集传输中断，尚未提交。先复核目录并接续其他集，5 分钟后再核对本集。");
                        return;
                    }
                    if(failure.RequiresDirectoryRefresh){
                        fullReadRequired=true;
                        permit.HoldEpisode(candidate.Collection,candidate.Episode,interruptedAt.AddMinutes(2));
                    }
                    autoState="waiting";
                    deferredTransferEpisode=candidate.Episode;
                    var delay=++transferFailures==1?TimeSpan.FromSeconds(30):CreatorReadRecovery.Delay(transferFailures-1);
                    retryDirectoryAt=DateTimeOffset.UtcNow+delay;
                    var reason=failure.InnerException is ArchiveRefreshRequiredException {Explanation.Length:>0} diff?
                        $"核对异常（{diff.Explanation}）":failure.RequiresDirectoryRefresh?"核对时发现目录有变动":"传输中断";
                    flowHint.Text=automaticHint.Text=status.Text=result.Text=
                        $"{candidate.Title} · {reason}，未发出投稿请求。{retryDirectoryAt.Value.ToLocalTime():HH:mm:ss} 后核对账号和合集，确认无重复再重新传输。";
                    return;
                }
                catch(UploadQuotaWaitException hold)when(!ct.IsCancellationRequested&&permit==slot&&
                    client?.Account==account&&account.Uid==hold.Uid){
                    using var deferred=new Store(RuntimePaths.Database);
                    permit.DeferQuota(deferred,account.Uid,candidate,DateTimeOffset.UtcNow,hold.Until);
                    WaitForQuota(permit,account,hold.Until);
                    return;
                }
                catch(NativePreuploadWait wait)when(!ct.IsCancellationRequested&&permit==slot&&client?.Account==account&&
                    account.Uid==wait.Uid&&!CreatorProfile.Paused){
                    using var deferred=new Store(RuntimePaths.Database);
                    if(!wait.EpisodeOnly)preuploadUntil=wait.Until;
                    var now=DateTimeOffset.UtcNow;
                    if(permit.TryDeferReserved(deferred,account.Uid,candidate,now))fullReadRequired=true;
                    else permit.DeferEpisode(deferred,account.Uid,candidate,now,
                        wait.Until>now?wait.Until-now:TimeSpan.FromSeconds(1));
                    autoState="waiting";
                    step=new("预上传暂缓",candidate.Fresh?.Subject??0,candidate.Episode);
                    Handoff($"{candidate.Title} · {wait.Message} 其他任务继续。");
                    return;
                }
                catch(EpisodeSynopsisException ex)when(!ct.IsCancellationRequested&&permit==slot&&client?.Account==account){
                    using var deferred=new Store(RuntimePaths.Database);
                    permit.DeferSynopsis(deferred,account.Uid,candidate,DateTimeOffset.UtcNow);
                    autoState="waiting";
                    step=new("获取单集中文简介",candidate.Fresh?.Subject??ex.Subject,candidate.Episode);
                    RecordIssue(ex,true);
                    Handoff($"{candidate.Title} · {ex.Message} 本集 10 分钟后再核对，立即接续其他集。");
                    reviewNote.Text=automaticHint.Text;
                    return;
                }
                catch(Exception ex)when(!ct.IsCancellationRequested&&permit==slot&&client?.Account==account&&
                    !CreatorProfile.Paused&&CanDeferUploadError(ex)){
                    using var deferred=new Store(RuntimePaths.Database);
                    // A timed-out POST and a pre-upload refusal both leave
                    // reservations, but only the latter is known unsent.
                    bool preupload=ex is NativeTransferException {PreuploadRefused406:true};
                    if(preupload)preuploadUntil=deferred.HoldPreupload(account.Uid,DateTimeOffset.UtcNow,((NativeTransferException)ex).RetryAfter);
                    bool episodeValidation=ex is InvalidDataException validation&&IsEpisodeScopedPublishValidation(validation);
                    if(permit.TryDeferReserved(deferred,account.Uid,candidate,DateTimeOffset.UtcNow)){
                        if(preupload&&long.TryParse(candidate.Collection,out var collection)){
                            var interruptedPost=deferred.NativePosts(account.Uid).SingleOrDefault(p=>p.Collection==collection&&p.Episode==candidate.Episode);
                            if(interruptedPost!=null&&deferred.ReceiptPartRefusalUntil(interruptedPost) is {} retryAt)
                                ScheduleUnsubmittedCheck(permit,interruptedPost,retryAt);
                        }
                        bool limited=NativeCreator.SingleArchiveLimit(ex);
                        step=new(preupload?"预上传被拒，未提交":limited?"单稿次数达上限，保留占位":"保留占位，核对平台回执",candidate.Fresh?.Subject??0,candidate.Episode);
                        RecordIssue(ex,true);
                        fullReadRequired=true;
                        Handoff(candidate.Title+(preupload?
                            " · 预上传 HTTP 406，尚未提交，核对目录后暂缓本集。":limited?
                            " · 单稿操作次数已达上限，保留回执待核，继续其他集。":
                            " · 已保留本集占位，先核对账号稿件和合集，不重复提交。"));
                        return;
                    }
                    // A revision may already have restored its predecessor on
                    // an explicit pre-upload failure. Never infer this on timeout.
                    if(!episodeValidation&&!(preupload&&candidate.Revision!=null))throw;
                    permit.DeferEpisode(deferred,account.Uid,candidate,DateTimeOffset.UtcNow,TimeSpan.FromMinutes(10));
                    autoState="waiting";
                    step=new(preupload?"预上传 HTTP 406，未提交":"当前集资料核对失败，转待复核",candidate.Fresh?.Subject??0,candidate.Episode);
                    RecordIssue(ex,true);
                    var retry=DateTimeOffset.UtcNow.AddMinutes(10);
                    Handoff($"{candidate.Title} · {step.Stage}，{retry.ToLocalTime():HH:mm:ss} 后再核对本集，其他任务继续。");
                    reviewNote.Text=automaticHint.Text;
                    return;
                }
                step=new("核对平台受理回执",0,receipt.Episode);
                ct.ThrowIfCancellationRequested();
                using var check=new Store(RuntimePaths.Database);
                permit.Complete(check,receipt);
                transferFailures=0;
                Handoff($"本次已受理 {permit.Accepted} 条 · 继续排片，后台单独回查审核状态。");
                return;
            }
            Disarm("transferring","已领取唯一名额，核验、传输和提交期间不会再次领取。");
            await Upload(ct);
            autoState="accepted";automaticHint.Text="平台已受理，自动额度已用完。后续状态请看「回执与核序」。";
        }catch(AlreadyPublicEpisodeException done)when(!ct.IsCancellationRequested&&slot==permit&&client?.Account==account){
            if(permit.Continuous)Handoff(done.Message);
            else Disarm("idle",done.Message);
        }catch(PrioritySelectionChangedException)when(!ct.IsCancellationRequested&&slot==permit&&permit.Continuous&&
            client?.Account==account){
            Handoff("整部优先已变化，先核对本轮目录和待处理集。");
        }catch(SeriesPostingStopped stop)when(!ct.IsCancellationRequested&&slot==permit&&permit.Continuous&&
            claimed!=null&&client?.Account==account&&account.Uid==stop.Uid){
            using var stopped=new Store(RuntimePaths.Database);
            if(!permit.ReleaseStoppedClaim(stopped,account.Uid,claimed,stop)){
                Disarm("held","停投时当前稿件的领取或回执已变化，先核对平台状态。");
                throw;
            }
            permit.DropStoppedShows(stopped,account.Uid,DateTimeOffset.UtcNow);
            fullReadRequired=true;
            string note=$"{claimed.Title} · 整部已停投，已保留待核记录。";
            if(permit.Count==0)Disarm("held",note);
            else Handoff(note+" 继续其他番。");
        }catch(ReadDeferredException)when(!ct.IsCancellationRequested&&slot==permit&&retryDirectoryAt!=null){
            autoState="waiting";
        }catch(UploadQuotaWaitException hold)when(!ct.IsCancellationRequested&&slot==permit&&hold.Uid==account.Uid){
            WaitForQuota(permit,account,hold.Until);
        }catch(Exception problem)when(!ct.IsCancellationRequested&&slot==permit&&permit.Continuous&&
            claimed==null&&client?.Account==account&&NativeCreator.DailyQuotaReached(problem)&&!NativeCreator.NeedsLogin(problem)){
            // A preparation read may observe the quota before Take. No
            // transfer or POST exists to release in this branch.
            if(!HoldPostingOnly(permit,account,problem))throw;
        }catch(Exception error) when(!ct.IsCancellationRequested&&client?.Account==account&&!NativeCreator.NeedsLogin(error)&&
            NativeCreator.SubmissionFrequencyRestricted(error)&&permit==slot&&permit.Continuous){
            CancelParallelEdit();
            using(var frequency=new Store(RuntimePaths.Database)){
                var now=DateTimeOffset.UtcNow;
                postingFrequencyUntil=frequency.StartSubmissionFrequencyHold(account.Uid,now);
                permit.DeferFrequency(frequency,account.Uid,now);
            }
            autoState="waiting";
            var retry=DateTimeOffset.UtcNow.AddMinutes(5);
            if(nextAfterReceipt is null||nextAfterReceipt>retry)nextAfterReceipt=retry;
            RecordIssue(error,true);
            status.Text=automaticHint.Text=flowHint.Text=FrequencyHoldLabel(postingFrequencyUntil??DateTimeOffset.UtcNow.AddHours(24))+" 到期后核对原投稿，再按名单接续。";
            return;
        }catch(Exception error)when(!ct.IsCancellationRequested&&slot==permit&&permit.Continuous&&
            client?.Account==account&&NativeCreator.VerificationRequired(error)){
            using var db=new Store(RuntimePaths.Database);
            permit.DeferVerification(db,account.Uid,claimed,DateTimeOffset.UtcNow);
            if(!WaitForPlatform(error))throw;
        }catch{
            if(slot!=null||autoState=="transferring")Disarm("held","自动任务已停止。请核对回执，未自动重投。");
            throw;
        }finally{
            preparedParts?.Dispose();
            if(claimed!=null)queue.ReleaseClaimedItem(claimed);
            foregroundExclusive=foregroundMultipart=false;
        }
    }

    async Task ReconcileMembershipInBackground(NativeCreator active,NativeIdentity user,
        NativeAutoSlot grant,CreatorDirectory data,CancellationToken ct){
        try{
            await ReconcileAccountMembership(active,user,grant,data,ct).ConfigureAwait(false);
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception ex)when(!closed){
            if(NativeCreator.VerificationRequired(ex)){
                await Dispatcher.InvokeAsync(()=>{
                    if(!ct.IsCancellationRequested&&slot==grant&&client==active&&active.Account==user)WaitForPlatform(ex);
                });
            }
            try{
                using var db=new Store(RuntimePaths.Database);
                db.RecordCreatorIssue(new CreatorFlowIssue("合集入集与核序后台任务",0,0),ex,true);
            }catch(Exception){}
        }
    }
    static bool CanDeferUploadError(Exception error){
        if(NativeCreator.NeedsLogin(error)||NativeCreator.RequiresPause(error)||IsPostingOnlyLimit(error))return false;
        // This path can return the turn only via TryDeferReserved. A
        // gateway response is never permission to release a pending POST.
        if(NativeCreator.UncertainSubmission(error))return true;
        if(NativeCreator.ResponseCode(error)!=null)return false;
        return error is NativeTransferException {PreuploadRefused406:true} or System.Text.Json.JsonException||
            CreatorReadRecovery.Temporary(error)||
            error is InvalidDataException bad&&(IsEpisodeScopedPublishValidation(bad)||
                bad.Message is "未获得完整平台回执，已阻断重投。" or "响应缺少状态码。");
    }
    internal static bool IsEpisodeScopedPublishValidation(InvalidDataException error){
        // Typed platform errors take precedence over words such as “稿件”
        // in a frequency refusal. Never route them through ReleaseUnsubmitted.
        if(NativeCreator.NeedsLogin(error)||NativeCreator.RequiresPause(error)||IsPostingOnlyLimit(error)||
           NativeCreator.ResponseCode(error)!=null)return false;
        var message=error.Message;
        if(string.IsNullOrWhiteSpace(message))return false;
        // These conditions invalidate the account-wide grant and must still
        // pause the workflow for a fresh sync or explicit user correction.
        string[] global={
            "账号","权限","授权","名单","绑定","登录","投稿范围","自动范围","分区",
            "目录过期","目录不完整","稿件目录","历史投稿与当前 Bangumi 关联不一致",
            "全流程已暂停","全流程已停止","未核实本次受理凭据"
        };
        if(global.Any(message.Contains))return false;
        return message.Contains("排片证据")||message.Contains("修订成片")||
            message.Contains("稿件")||message.Contains("原稿")||message.Contains("换片后平台回执")||
            message.Contains("成片")||message.Contains("核验")||message.Contains("资料");
    }
    internal static bool ShouldPrepareLocal(PriorityMode priority,string localKind,string? readyKind,bool postingHeld)=>
        postingHeld||readyKind==null||DispatchSettings.Rank(priority,localKind)<DispatchSettings.Rank(priority,readyKind);
    internal CreatorReply HandleCommand(string command){
        CreatorReply Reply(bool ok,string state,string msg)=>new(ok,state,msg,client?.Account!=null,slot!=null,
            running!=null||controlling||parallelSeries!=null||parallelEdit!=null,submit.IsEnabled,
            queue.Current?.Episode??parallelSeries?.Transfer.Item.Episode??0,CurrentReceiptCount??0){Workflow=CaptureWorkflowRuntime()};
        if(closed)return Reply(false,"closed","工作台已关闭。");
        if(command=="status")return Reply(true,CreatorProfile.Paused?"paused":autoState,StageLabel);
        if(CreatorCommandServer.TryParseQueueSnapshot(command,out var itemOffset,out var itemLimit,
            out var groupOffset,out var groupLimit)){
            var snapshot=queue.GetWorkflowSnapshot(itemOffset,itemLimit,groupOffset,groupLimit);
            if(client?.Account==null||snapshot.AccountUid!=client.Account.Uid||!snapshot.Available)
                return Reply(false,"unavailable","账号目录尚未同步完成，暂不能提供完整队列快照。");
            // This in-process reply is deliberately narrower than the UI model. It is read-only,
            // has no account identifier, and carries leaf names only instead of local paths.
            var safe=CreatorCommandServer.SafeQueueSnapshot(snapshot);
            return Reply(true,snapshot.State,"已读取工作台当前队列快照。") with{Snapshot=safe};
        }
        if(command=="cancel"){
            var pending=CreatorProfile.HasInterruptedFlow;
            RevokeInterruptedFlow();
            if(slot==null&&!controlling&&autoState!="transferring"&&!waitingForFlow&&!startRequested)
                return pending?Reply(!CreatorProfile.HasInterruptedFlow,"cancelled",CreatorProfile.HasInterruptedFlow?
                    "尚未确认接续许可清除，本次不会自动接续。":"已取消中断接续。"):Reply(false,"idle","没有可取消的自动任务。");
            if(autoState=="transferring")running?.Cancel();
            CancelAutomation();return Reply(true,"cancelled","已请求停止，请核对回执。");
        }
        if(command is not ("prepare" or "run-once"))return Reply(false,"invalid","未知命令。");
        if(waitingForFlow||slot is {Continuous:true})return Reply(false,"flow","全流程由工作台调度，不能插入单次任务。");
        if(command=="run-once"&&slot==null)return Reply(false,"unarmed","没有工作台授权的单次自动任务。");
        if(command=="prepare"&&slot!=null)return Reply(false,"armed","已有自动任务，不能替换排片。");
        if(client?.Account==null||client.Directory==null||CreatorProfile.Paused)return Reply(false,"offline","需在工作台登录并完整同步。");
        if(controlling||running!=null||!inspection.IsCompleted)return Reply(false,"busy","已有任务正在执行。");
        if(DateTimeOffset.UtcNow-lastCheck<TimeSpan.FromSeconds(15))return Reply(false,"cooldown","刚完成核对，请查询状态。");
        _=CheckLocal(command=="run-once");
        return Reply(true,autoState,"已安排核对，请查询状态及平台回执。");
    }
}

