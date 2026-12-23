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
    DateTimeOffset? postingFrequencyUntil;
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
    void WaitForQuota(NativeAutoSlot permit,NativeIdentity owner,DateTimeOffset until){
        MarkQuota(owner.Uid,until);
        if(!permit.Continuous){Disarm("held",QuotaLabel(until));status.Text=automaticHint.Text;return;}
        autoState="waiting";
        var poll=DateTimeOffset.UtcNow.AddMinutes(5);
        nextAfterReceipt=until<poll?until:poll;
        automaticHint.Text=status.Text=flowHint.Text=QuotaLabel(until)+" · 保留下载、出片和回查，届时先核对账号与回执。";
        BeginParallelReview(permit,owner,null);
    }
    int receiptCount;
    string autoState="idle";
    bool controlling;
    DateTimeOffset? NextReadAt=>nextAfterReceipt is {} receipt&&(retryDirectoryAt==null||receipt>retryDirectoryAt)
        ?receipt:retryDirectoryAt;
    void ScheduleDirectoryRetry(DateTimeOffset due){
        if(!localScan.IsEnabled)return;
        localScan.Stop();
        var delay=due-DateTimeOffset.UtcNow;
        localScan.Interval=delay>TimeSpan.Zero?delay+TimeSpan.FromMilliseconds(150):TimeSpan.FromMilliseconds(500);
        localScan.Start();
    }
    void AddAutomation(StackPanel panel){
        queue.PrepareLocal.Click+=async(_,_)=>{
            if(closed||running!=null||slot!=null||controlling||client?.Account is not {} user||queue.NextLocal is not {} task)return;
            await Run(ct=>PrepareLibraryItem(task,null,user,ct));
        };
        singleOptions.Content=new StackPanel{Children={freshOnly,automate,automaticHint}};
        panel.Children.Add(singleOptions);
        automate.Click+=async(_,_)=>{
            if(slot!=null){CancelAutomation();return;}
            if(closed||running!=null||client?.Account==null||client.Directory==null||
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
        var automateEnabled=!closed&&!live&&!waitingForFlow&&(enabled||running==null&&!controlling&&client?.Account!=null&&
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
        CancelParallelReview();
        ResetFocusedReviews();
        startRequested=false;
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
        nextAfterReceipt=null;retryDirectoryAt=null;directoryFailures=transferFailures=deferredTransferEpisode=0;
        postingFrequencyUntil=null;
        ClearRecoveryGrant();
        ReleaseFlow();
        automaticHint.Text=message;
    }
    void CancelAutomation()=>StopAutomaticRun("本次自动任务已取消，已提交的稿件不会撤回。");
    internal bool CancelForScopePause(string message,string show=""){
        if(closed||slot==null&&!waitingForFlow&&autoState!="transferring")return false;
        if(show.Length>0){
            if(slot is {} grant&&!grant.Approved.Any(x=>x.Show==show))return false;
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
        if(publish&&slot==null)return;
        // Only an interrupted read-only sync can request recovery. Never infer a
        // retry from a missing directory after a write or from a restored login.
        bool resync=publish&&slot is {Continuous:true}&&retryDirectoryAt!=null&&autoState=="waiting";
        if(client.Directory==null&&!resync)return;
        bool postingHeld=false;
        if(publish&&slot is {Continuous:true}&&client.Account is {} holdOwner){
            var now=DateTimeOffset.UtcNow;
            using var holdDb=new Store(RuntimePaths.Database);
            postingHeld=holdDb.PostingHoldActive(holdOwner.Uid,now);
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
        try{
            await Run(async ct=>{
                var expected=slot;
                var active=client!;
                if(active.Account is not {} owner){
                    Disarm("held","目录不完整，请重新同步。");return;
                }
                var data=active.Directory;
                var age=data==null?TimeSpan.MaxValue:DateTimeOffset.UtcNow-data.Captured;
                queue.Scope=expected;
                // The complete snapshot has a bounded lifetime. Normal handoffs
                // consume only focused reads and never reset its age.
                if(publish&&expected is {Continuous:true} grant&&!resync&&data!=null&&
                   age>=TimeSpan.Zero&&age<FullRefreshAge&&!fullReadRequired&&!(trafficReadAt<=DateTimeOffset.UtcNow)&&
                   (!forceRefresh||starting&&CanStartFromSnapshot(active,owner,grant,data))){
                    if(!await ContinueWithTargets(active,owner,grant,data,ct,starting))return;
                    data=active.Directory;
                }
                else if(publish&&expected!=null&&(resync||forceRefresh||
                    nextAfterReceipt is {} receiptDue&&!postingHeld&&DateTimeOffset.UtcNow>=receiptDue||age>=timer.Interval||
                    expected.Continuous)){
                    using(var db=new Store(RuntimePaths.Database)){
                        if(!expected.SameScope(db,owner.Uid,DateTimeOffset.UtcNow)||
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
        }finally{
            controlling=false;
            if(autoState is "preparing" or "checking")Disarm("held","核对未完成，未继续自动操作。");
            Controls();
        }
    }
    async Task TryAutoSubmit(CancellationToken ct){
        if(slot is not {} permit||client?.Account is not {} account)return;
        ct.ThrowIfCancellationRequested();
        step=new("核对自动投稿名单与优先级");
        try{
            if(permit.Continuous&&client.Directory is {} membershipData&&
                await ReconcileAccountMembership(client,account,permit,membershipData,ct))return;
            bool postingHeld=false;
            if(permit.Continuous){
                using var holds=new Store(RuntimePaths.Database);
                postingHeld=holds.PostingHoldActive(account.Uid,DateTimeOffset.UtcNow);
            }
            if(permit.IncludesLocal&&queue.NextLocal is {} local&&
                !ParallelReviewRunning&&
                ShouldPrepareLocal(queue.Priority,local.Kind,queue.Current==null?null:queue.CurrentKind,postingHeld)&&
                (postingHeld||!permit.Continuous||queue.Priority!=PriorityMode.Repairs)){
                await PrepareLibraryItem(local,permit,account,ct);
            }
            step=new("核对补档、修订和待建合集");
            if(permit.Continuous&&!await PrepareNext(permit,account,ct))return;
            // Daily quota blocks only the final posting step. Keep local intake,
            // GPU rendering, review revisions and membership reconciliation live.
            using(var before=new Store(RuntimePaths.Database)){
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
                    var until=frequency.SubmissionFrequencyUntil(account.Uid,DateTimeOffset.UtcNow);
                    if(until is {} activeUntil){
                        postingFrequencyUntil=activeUntil;
                        autoState="waiting";
                        var retry=DateTimeOffset.UtcNow.AddMinutes(5);
                        if(nextAfterReceipt is null||nextAfterReceipt>retry)nextAfterReceipt=retry;
                        status.Text=automaticHint.Text=flowHint.Text=FrequencyHoldLabel(activeUntil);
                        return;
                    }
                    postingFrequencyUntil=null;
                }
            }
            step=new("核对投稿资格和分区",queue.Current?.Fresh?.Subject??0,queue.Current?.Episode??0);
            using(var db=new Store(RuntimePaths.Database)){
                if(!permit.SameScope(db,account.Uid,DateTimeOffset.UtcNow)||CreatorProfile.Paused||rights.SelectedIndex!=0){
                    Disarm("held","权限、账号、有效期或队列已变化，自动投稿已停止。");return;
                }
                if(queue.RankingFailed){Disarm("held","排片失败，请核对原因。");return;}
                if(queue.Current is not {} item){
                    autoState="waiting";
                    if(permit.Continuous&&(membershipAuditOutstanding||db.NativePosts(account.Uid).Any(p=>p.Aid>0&&permit.HasCollection(p.Collection)&&
                        p.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")))
                        nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(30);
                    if(ParallelReviewRunning){
                        status.Text=automaticHint.Text="修订成片正在后台制作，完成后按优先级重新排片。";
                        return;
                    }
                    automaticHint.Text=$"正在等待可投成片 · {permit.Count} 部 · 已受理 {permit.Accepted} 条 · 每 2 分钟核对本机队列。";
                    status.Text="暂无匹配的已核验成片，继续等待。";return;
                }
                var category=tid.SelectedItem as NativeCategory;
                var reason=client.SubmissionBlock(item,category,media.Verified(item),true,"");
                if(reason!=null||category==null){Disarm("held",reason??"分区不明确。");return;}
                permit.Take(db,account.Uid,item,category,DateTimeOffset.UtcNow);
            }
            if(permit.Continuous){
                autoState="transferring";
                automaticHint.Text=$"正在处理第 {queue.Current!.Episode} 话 · 本次已受理 {permit.Accepted} 条 · 完成后接续下一条。";
                flowHint.Text=automaticHint.Text;
                var candidate=queue.Current!;
                NativePost receipt;
                try{receipt=await Upload(ct);}
                catch(PreSubmitInterruption failure)when(!ct.IsCancellationRequested&&permit==slot&&
                    client?.Account==account&&account.Uid==failure.Uid&&!CreatorProfile.Paused){
                    using var deferred=new Store(RuntimePaths.Database);
                    permit.DeferTransfer(deferred,account.Uid,candidate,failure,DateTimeOffset.UtcNow);
                    step=new(failure.RequiresDirectoryRefresh?"提交前目录有变动":"投稿前传输中断",failure.Subject,candidate.Episode);
                    RecordIssue(failure.InnerException!,true);
                    autoState="waiting";
                    deferredTransferEpisode=candidate.Episode;
                    var delay=++transferFailures==1?TimeSpan.FromSeconds(30):CreatorReadRecovery.Delay(transferFailures-1);
                    retryDirectoryAt=DateTimeOffset.UtcNow+delay;
                    var reason=failure.InnerException is ArchiveRefreshRequiredException {Explanation.Length:>0} diff?
                        $"核对异常（{diff.Explanation}）":failure.RequiresDirectoryRefresh?"核对时发现目录有变动":"传输中断";
                    flowHint.Text=automaticHint.Text=status.Text=result.Text=
                        $"第 {candidate.Episode} 集{reason}，未发出投稿请求。{retryDirectoryAt.Value.ToLocalTime():HH:mm:ss} 后核对账号和合集，确认无重复再重新传输。";
                    return;
                }
                catch(UploadQuotaWaitException hold)when(!ct.IsCancellationRequested&&permit==slot&&
                    client?.Account==account&&account.Uid==hold.Uid){
                    using var deferred=new Store(RuntimePaths.Database);
                    permit.DeferQuota(deferred,account.Uid,candidate,DateTimeOffset.UtcNow);
                    WaitForQuota(permit,account,hold.Until);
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
        }catch(ReadDeferredException)when(!ct.IsCancellationRequested&&slot==permit&&retryDirectoryAt!=null){
            autoState="waiting";
        }catch(UploadQuotaWaitException hold)when(!ct.IsCancellationRequested&&slot==permit&&hold.Uid==account.Uid){
            WaitForQuota(permit,account,hold.Until);
        }catch(Exception error) when(NativeCreator.SubmissionFrequencyRestricted(error)&&permit==slot&&permit.Continuous){
            using(var frequency=new Store(RuntimePaths.Database))
                postingFrequencyUntil=frequency.StartSubmissionFrequencyHold(account.Uid,DateTimeOffset.UtcNow);
            autoState="waiting";
            var retry=DateTimeOffset.UtcNow.AddMinutes(5);
            if(nextAfterReceipt is null||nextAfterReceipt>retry)nextAfterReceipt=retry;
            RecordIssue(error,true);
            status.Text=automaticHint.Text=flowHint.Text=FrequencyHoldLabel(postingFrequencyUntil??DateTimeOffset.UtcNow.AddHours(24))+" 原投稿保持待核；未触发重投。";
            return;
        }catch{
            if(slot!=null||autoState=="transferring")Disarm("held","自动任务已停止。请核对回执，未自动重投。");
            throw;
        }
    }
    internal static bool ShouldPrepareLocal(PriorityMode priority,string localKind,string? readyKind,bool postingHeld)=>
        postingHeld||readyKind==null||DispatchSettings.Rank(priority,localKind)<DispatchSettings.Rank(priority,readyKind);
    internal CreatorReply HandleCommand(string command){
        CreatorReply Reply(bool ok,string state,string msg)=>new(ok,state,msg,client?.Account!=null,slot!=null,
            running!=null||controlling,submit.IsEnabled,queue.Current?.Episode??0,receiptCount){Workflow=CaptureWorkflowRuntime()};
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
            if(slot==null&&!controlling&&autoState!="transferring"&&!waitingForFlow&&!startRequested)
                return Reply(false,"idle","没有可取消的自动任务。");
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

