using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly OwnerReadPace ownerReads=new();
    CancellationTokenSource? lockRead;
    DateTimeOffset nextLockRead;
    readonly Dictionary<long,DateTimeOffset> lockRetry=new();

    void CancelLockReads(){
        nextLockRead=default;
        lockRetry.Clear();
        lockRead?.Cancel();
    }

    // A bulk status change must be inspected even when the affected show is
    // not next in the upload order. This loop has no transfer or submit path.
    async Task CheckLockedArchives(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,CreatorDirectory directory){
        var now=DateTimeOffset.UtcNow;
        if(lockRead!=null||VerificationPending||now<nextLockRead||MaintenanceGrant!=grant||!ReferenceEquals(active.Directory,directory)||
           !ReferenceEquals(active.Account,owner)||!directory.Videos.Any(x=>x.State==-4)||!NativeRepairPlan.Complete(directory))return;
        using var scope=new CancellationTokenSource();
        lockRead=scope;
        nextLockRead=now.AddMinutes(2);
        var ct=scope.Token;
        int episode=0;
        int changed=0;
        bool Current()=>!ct.IsCancellationRequested&&!closed&&!VerificationPending&&slot==grant&&client==active&&
            ReferenceEquals(active.Account,owner)&&ReferenceEquals(active.Directory,directory)&&
            NativeRepairPlan.CurrentTimestamp(directory.Captured,DateTimeOffset.UtcNow)&&grant.ValidAt(DateTimeOffset.UtcNow);
        void RefreshOutcomes(){
            if(changed==0||!Current())return;
            using var db=new Store(RuntimePaths.Database);
            UpdateReviews(db,owner.Uid);
            UpdateJournal();
            InvalidateMembershipAudit();
            changed=0;
        }
        try{
            foreach(long id in lockRetry.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())lockRetry.Remove(id);
            var deferred=lockRetry.Keys.ToHashSet();
            var rows=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return db.LockChecks(owner.Uid,directory,grant,deferred,now);
            },ct);
            foreach(var candidate in rows){
                if(!Current()||MaintenanceGrant!=grant)break;
                // Only this background lane waits. A render may skip a busy
                // probe and scan for unrelated local work without sleeping.
                while(Current()&&ownerReads.Remaining is var delay&&delay>TimeSpan.Zero)
                    await Task.Delay(delay,ct);
                if(!Current()||MaintenanceGrant!=grant)break;
                var row=candidate.Review;
                episode=row.Episode;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                lockRetry[row.Aid]=DateTimeOffset.UtcNow.AddMinutes(2);
                try{
                    using var db=new Store(RuntimePaths.Database);
                    bool Valid()=>Current()&&!timeout.IsCancellationRequested&&grant.AllowsReview(row)&&
                        !grant.IsClaiming(row.Collection,row.Episode)&&!CreatorProfile.Paused&&
                        grant.SameWorkflow(db,owner.Uid,DateTimeOffset.UtcNow);
                    if(!Valid())continue;
                    if(candidate.Historical is {} target){
                        using var turn=ownerReads.TryBegin();
                        if(turn==null){lockRetry.Remove(row.Aid);nextLockRead=default;continue;}
                        var evidence=await active.InspectOriginalAsync(candidate.Post,row,timeout.Token);
                        if(!Valid()||MaintenanceGrant!=grant)continue;
                        if(db.SaveWorkflowInspection(target,directory,evidence,grant,timeout.Token)){
                            repairPlan.UpdateInspection(directory,db.DisplayRepair(target));
                            changed++;
                        }
                    }else{
                        // Use the same identity, CID and account checks as the
                        // render gate. A positive result grants no work here.
                        await active.ReviewBeforePreparationAsync(db,row,directory,Valid,ownerReads,timeout.Token);
                        if(!Current()||MaintenanceGrant!=grant)break;
                        if(!db.NativeReviews(owner.Uid).Contains(row))changed++;
                    }
                    if(changed>=4)RefreshOutcomes();
                }catch(OperationCanceledException)when(!ct.IsCancellationRequested&&timeout.IsCancellationRequested){
                    // The timeout belongs to this original alone.
                }catch(Exception ex)when(!ct.IsCancellationRequested&&CreatorReadRecovery.Temporary(ex)&&
                    !NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&!NativeCreator.VerificationRequired(ex)&&
                    !NativeCreator.SubmissionFrequencyRestricted(ex)&&!NativeCreator.DailyQuotaReached(ex)){
                    if(!Current())break;
                    using var log=new Store(RuntimePaths.Database);
                    log.RecordCreatorIssue(new CreatorFlowIssue("锁定原稿回查",0,episode),ex,true);
                }
            }
            RefreshOutcomes();
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e)when(e is not OutOfMemoryException){
            if(closed||client!=active||!ReferenceEquals(active.Account,owner)||slot!=grant)return;
            if(WaitForPlatform(e,new("锁定原稿回查",0,episode))||!Current())return;
            try{
                using var log=new Store(RuntimePaths.Database);
                if(NativeCreator.DailyQuotaReached(e)||NativeCreator.SubmissionFrequencyRestricted(e)){
                    RememberPostingLimit(log,owner.Uid,e);
                    nextLockRead=DateTimeOffset.UtcNow.AddMinutes(10);
                }else if(NativeCreator.NeedsLogin(e)||NativeCreator.RequiresPause(e)){
                    if(NativeCreator.RequiresPause(e))try{profile.Pause();}catch(System.IO.IOException){}
                    StopAutomaticRun("账号登录已失效或平台要求验证，停止继续提交。");
                }
                log.RecordCreatorIssue(new CreatorFlowIssue("锁定原稿回查",0,episode),e,true);
            }catch(Exception failure)when(failure is not OutOfMemoryException){
                System.Diagnostics.Trace.TraceError($"锁定原稿回查 {e.GetType().Name}，日志 {failure.GetType().Name}");
            }
        }finally{
            if(ReferenceEquals(scope,lockRead))lockRead=null;
            if(!ct.IsCancellationRequested&&slot==grant&&!ReferenceEquals(active.Directory,directory))nextLockRead=default;
        }
    }
}
