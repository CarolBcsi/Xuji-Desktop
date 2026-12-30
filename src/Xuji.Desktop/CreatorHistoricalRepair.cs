using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    async Task SubmitHistoricalRepair(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorQueueItem item,CancellationToken ct){
        var replacement=item.HistoricalRepost!=null;
        if((item.Historical!=null)==replacement||item.Revision is not {} row||active.Directory is not {} directory||
            !grant.Continuous||grant!=cleanupGrant)throw new InvalidDataException("没有对应历史原稿的全流程授权。");
        bool finished=false,started=false;
        using var db=new Store(RuntimePaths.Database);
        void CheckUi(){
            ct.ThrowIfCancellationRequested();
            if(closed||active!=client||active.Account!=owner||slot!=grant||queue.Current!=item||
                !ReferenceEquals(active.Directory,directory)||rights.SelectedIndex!=0||follow.IsChecked!=true||
                CreatorProfile.Paused||flowOwner?.PreparingFlow!=true||!grant.Includes(item)||
                tid.SelectedItem is not NativeCategory selected||selected!=grant.SelectedCategory)
                throw new InvalidDataException("账号、原稿或修订权限已更新，等待重新核对。");
        }
        void Guard(){
            CheckEditUi(Dispatcher,CheckUi,ct);
            NativePreuploadGate.Check(db,owner.Uid);
        }
        var progress=new Progress<NativeProgress>(value=>{
            if(finished||closed||ct.IsCancellationRequested||slot!=grant||active!=client)return;
            status.Text=flowHint.Text=$"{row.Title} · {value.Step}";
            if(value.Total<=0||value.Bytes<=0)return;
            autoState="transferring";
            if(!started){
                started=true;
                if(!replacement)queue.SetEditActivity(row,"transmitting");
                BeginParallelReview(grant,owner,item);
            }
            bar.IsIndeterminate=false;
            bar.Value=(double)value.Bytes/value.Total;
            if(replacement)status.Text=flowHint.Text=$"历史补档另投 · {row.Title} · {bar.Value:P0}";
        });
        try{
            Guard();
            if(replacement){
                // A replacement is a new upload. It must never fall through to
                // either the unrestricted upload path or a second attempt at editing.
                step=new("复核历史补档权限和短版成片",0,item.Episode);
                var receipt=await TransferWithReviews(active,owner,grant,item,
                    token=>NativePreuploadGate.RunAsync(db,owner.Uid,
                        ()=>db.RunHistoricalReplacementAsync(active,grant,item,Guard,progress,token)),ct);
                if(closed||active!=client||slot!=grant||ct.IsCancellationRequested)return;
                editReadAfter.Remove(row.Aid);
                transferFailures=0;
                Handoff($"{receipt.Title} · 历史补档已另投，正在核对新稿视频编号，保留原稿。");
                return;
            }
            foregroundEdit=row;
            editTransferTitle=row.Title;
            step=new(row.Restricted?"核对历史原稿和加长修订":"核对历史原稿和短版成片",0,item.Episode);
            queue.SetEditActivity(row,"checking");
            var outcome=await TransferWithReviews(active,owner,grant,item,
                token=>NativePreuploadGate.RunAsync(db,owner.Uid,
                    ()=>db.RunHistoricalEditAsync(active,grant,item,Guard,progress,token)),ct);
            if(closed||active!=client||slot!=grant||ct.IsCancellationRequested)return;
            if(outcome is NativeEditOutcome.Submitted or NativeEditOutcome.Unconfirmed){
                editReadAfter.Remove(row.Aid);
                nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(2);
                TrafficNotice(row.Title+(outcome==NativeEditOutcome.Submitted?" · 已受理历史原稿编辑，正在回读视频编号。":
                    " · 历史原稿编辑结果待确认，已保留原稿和回执。"));
            }else{
                grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(5));
                Handoff($"{row.Title} · 原稿编辑条件已变化，按最新详情重新排片。");
            }
        }catch(NativePreuploadWait wait)when(wait.Uid==owner.Uid&&!ct.IsCancellationRequested&&
            !closed&&active==client&&slot==grant&&ReferenceEquals(owner,active.Account)){
            if(wait.EpisodeOnly)grant.HoldEpisode(item.Collection,item.Episode,wait.Until);
            else preuploadUntil=wait.Until;
            if(wait.InnerException is {} refusal)
                db.RecordCreatorIssue(new CreatorFlowIssue(replacement?"历史补档另投预上传":"历史原稿修订预上传",0,row.Episode),refusal,true);
            Handoff(wait.EpisodeOnly?row.Title+" · "+wait.Message+"其他稿件继续。":PreuploadLabel(wait.Until));
        }catch(HistoricalRepostUnconfirmedException)when(replacement&&!ct.IsCancellationRequested&&
            !closed&&active==client&&slot==grant){
            // The pre-send reservation is durable. A missing acknowledgment
            // can be reconciled by exact CID, never by a second POST.
            editReadAfter.Remove(row.Aid);
            Handoff($"{row.Title} · 历史补档回执待核，自动核对新稿，不重复提交。");
        }catch(Exception error)when(!ct.IsCancellationRequested&&!NativeCreator.RequiresPause(error)&&
            !NativeCreator.SubmissionFrequencyRestricted(error)&&!NativeCreator.DailyQuotaReached(error)&&
            !NativeCreator.NeedsLogin(error)&&error is not UploadQuotaWaitException&&(ReadTrouble(error)||error is IOException)){
            db.RecordCreatorIssue(new CreatorFlowIssue(replacement?"历史补档另投":"历史原稿修订",0,row.Episode),error,true);
            grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
            Handoff($"{row.Title} · 暂缓本集修订，优先核实历史稿件回执。");
        }finally{
            finished=true;
            if(!replacement){
                foregroundEdit=null;editTransferTitle="";
                queue.EndEditActivity(row);
            }
        }
    }

    async Task ReadHistoricalEdit(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CancellationToken ct,CreatorQueueItem? transferring=null){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var pending=db.PendingHistoricalEdits(owner.Uid).Where(p=>grant.HasCollection(p.Target.Collection)&&
            p.Target.Original.Aid!=transferring?.Revision?.Aid&&editReadAfter.GetValueOrDefault(p.Target.Original.Aid)<=now)
            .OrderBy(p=>editReadAfter.GetValueOrDefault(p.Target.Original.Aid)).ThenByDescending(p=>p.Receipt.Sent)
            .FirstOrDefault();
        if(pending==null){
            await ReadHistoricalRepost(db,active,owner,grant,transferring,now,ct);
            return;
        }
        var post=pending.Post;
        editReadAfter[post.Aid]=now+pending.Receipt.ReadInterval(now);
        try{
            var detail=await active.ReadOwnArchiveAsync(post,ct);
            CheckTargetScope(active,owner,grant,ct);
            if(!db.MatchHistoricalEdit(pending,detail)){
                ObservePendingProcessing(active,owner,grant,post,pending.Receipt,detail,ct);
                return;
            }
            editReadAfter.Remove(post.Aid);
            reviewNotBefore.Remove(post.Aid);
            changedCollections.Add(post.Collection);
            UpdateReviews(db,owner.Uid);
            reviewNote.Text=$"{post.Title} · 已回读原稿的新视频编号，继续核对审核与合集。";
        }catch(Exception error)when(!ct.IsCancellationRequested&&ReadTrouble(error)){
            db.RecordCreatorIssue(new CreatorFlowIssue("回读历史原稿编辑",0,post.Episode),error,true);
        }
    }

    async Task ReadHistoricalRepost(Store db,NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorQueueItem? transferring,DateTimeOffset now,CancellationToken ct){
        var due=db.PendingHistoricalReposts(owner.Uid)
            .Where(p=>grant.HasCollection(p.Target.Collection)&&
                p.Target.Original.Aid!=transferring?.Revision?.Aid&&
                (transferring==null||p.Target.Collection.ToString()!=transferring.Collection||p.Target.Episode!=transferring.Episode)&&
                editReadAfter.GetValueOrDefault(p.Target.Original.Aid)<=now)
            .OrderBy(p=>editReadAfter.GetValueOrDefault(p.Target.Original.Aid)).ThenByDescending(p=>p.Sent);
        foreach(var pending in due){
            long original=pending.Target.Original.Aid;
            editReadAfter[original]=now+new NativeEditReceipt(pending.Cid,pending.Sent,pending.Aid>0).ReadInterval(now);
            if(pending.ReadTarget(active.Directory) is not {} post)continue;
            try{
                var detail=await active.ReadOwnArchiveAsync(post,ct);
                CheckTargetScope(active,owner,grant,ct);
                if(!db.MatchHistoricalRepost(pending,detail))return;
                editReadAfter.Remove(original);
                reviewNotBefore.Remove(post.Aid);
                changedCollections.Add(post.Collection);
                UpdateReviews(db,owner.Uid);
                reviewNote.Text=$"{post.Title} · 已核实历史补档的新稿和视频编号，继续回查审核与合集。";
            }catch(Exception error)when(!ct.IsCancellationRequested&&ReadTrouble(error)){
                db.RecordCreatorIssue(new CreatorFlowIssue("回读历史补档新稿",0,post.Episode),error,true);
            }
            return;
        }
    }

    bool checkingHistory;
    DateTimeOffset nextHistoryCheck;
    readonly Dictionary<(long Uid,long Aid),DateTimeOffset> historyRetry=new();

    // One read beside a transfer or a queue pass. No lock on the publishing lane,
    // and no writes to native_posts or native_reviews from the inspection itself.
    async Task CheckHistoricalArchive(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorDirectory directory,CancellationToken ct){
        var now=DateTimeOffset.UtcNow;
        if(checkingHistory||VerificationPending||now<nextHistoryCheck||closed||!grant.Continuous||
            ct.IsCancellationRequested||slot!=grant||client!=active||active.Account!=owner||
            !ReferenceEquals(active.Directory,directory))return;
        checkingHistory=true;
        nextHistoryCheck=now.AddSeconds(10);
        NativeRepairItem? target=null;
        try{
            var deferred=historyRetry.Where(e=>e.Key.Uid==owner.Uid&&e.Value>now).Select(e=>e.Key.Aid).ToHashSet();
            var allowed=grant.Approved;
            target=await Task.Run(()=>{
                ct.ThrowIfCancellationRequested();
                using var scan=new Store(RuntimePaths.Database);
                var pending=scan.PendingHistoricalEdits(owner.Uid).Select(p=>p.Target.Original.Aid)
                    .Concat(scan.PendingHistoricalReposts(owner.Uid).Select(p=>p.Target.Original.Aid)).ToHashSet();
                return scan.HistoricalForPreparation(owner.Uid,directory,grant,inspect:true).FirstOrDefault(r=>
                    !r.MissingLockProbe&&!pending.Contains(r.Original.Aid)&&!deferred.Contains(r.Original.Aid)&&allowed.Contains((r.ShowId,r.Subject,r.Collection.ToString()))&&
                    scan.HistoricalEvidence(r)?.Due(now)!=false);
            },ct);
            if(closed||ct.IsCancellationRequested||slot!=grant||active.Account!=owner||
                client!=active||!ReferenceEquals(active.Directory,directory))return;
            if(target==null){nextHistoryCheck=now.AddMinutes(1);return;}
            CheckTargetScope(active,owner,grant,ct);
            if(!grant.HasCollection(target.Collection))return;
            var key=(owner.Uid,target.Original.Aid);
            using var turn=ownerReads.TryBegin();
            if(turn==null||VerificationPending)return;
            historyRetry[key]=now.AddMinutes(2);
            var keys=target.InspectionKeys();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var evidence=await active.InspectOriginalAsync(keys.Post,keys.Review,timeout.Token);
            if(timeout.IsCancellationRequested||closed||!ReferenceEquals(active.Directory,directory))return;
            CheckTargetScope(active,owner,grant,ct);
            var observed=await Task.Run(()=>{
                ct.ThrowIfCancellationRequested();
                using var save=new Store(RuntimePaths.Database);
                return grant.HasCollection(target.Collection)&&save.SaveWorkflowInspection(target,directory,evidence,grant,ct)?
                    save.DisplayRepair(target):null;
            },ct);
            if(observed!=null&&!closed&&!ct.IsCancellationRequested&&slot==grant&&active==client&&
                active.Account==owner&&ReferenceEquals(active.Directory,directory)){
                historyRetry.Remove(key);
                repairPlan.UpdateInspection(directory,observed);
                if(observed.Ready&&grant.HasCollection(observed.Collection)){
                    using var check=new Store(RuntimePaths.Database);
                    if(check.HistoricalEvidence(observed) is {Code:"edit_attempt" or "repost_allowed",Cid:>0} proof&&
                        !proof.Due(DateTimeOffset.UtcNow)){
                        supersededRenderPlan=queue.NativePlan;
                        refreshRenderPlan=renderReady=true;
                        if(running!=null)BeginParallelReview(grant,owner,queue.Current);
                        else if(!controlling)ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
                    }
                }
            }
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e)when(e is not OutOfMemoryException){
            if(closed||ct.IsCancellationRequested||slot!=grant||client!=active||active.Account!=owner)return;
            try{
                using var log=new Store(RuntimePaths.Database);
                if(NativeCreator.DailyQuotaReached(e)||NativeCreator.SubmissionFrequencyRestricted(e)){
                    // A read cannot reject the unrelated in-flight POST. Record the
                    // account hold without releasing another task's reservation.
                    RememberPostingLimit(log,owner.Uid,e);
                    nextHistoryCheck=DateTimeOffset.UtcNow.AddMinutes(10);
                }else if(WaitForPlatform(e,new("历史原稿定点回查",0,target?.Episode??0)))return;
                else if(NativeCreator.NeedsLogin(e)||NativeCreator.RequiresPause(e)){
                    if(NativeCreator.RequiresPause(e))try{profile.Pause();}catch(System.IO.IOException){}
                    StopAutomaticRun("账号登录已失效或平台要求验证，停止继续提交。");
                }
                log.RecordCreatorIssue(new CreatorFlowIssue("历史原稿定点回查",0,target?.Episode??0),e,true);
            }catch(Exception failure)when(failure is not OutOfMemoryException){
                System.Diagnostics.Trace.TraceError($"历史原稿回查 {e.GetType().Name}，日志 {failure.GetType().Name}");
            }
        }finally{checkingHistory=false;}
    }
}
