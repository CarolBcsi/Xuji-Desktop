using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal static bool CanMaintainDuringUpload(NativePost post,CreatorQueueItem uploading,CreatorDirectory directory,long uid,
        bool privateRead=false)=>
        post.Uid==uid&&post.Aid>0&&post.Aid!=uploading.Revision?.Aid&&post.Title!=uploading.Title&&
        (post.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)!=uploading.Collection||
            privateRead&&uploading.Revision==null&&uploading.PartOrigins==null&&post.Episode!=uploading.Episode)&&
        post.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核"&&
        directory.Videos.Any(v=>v.Aid==post.Aid&&v.Bvid==post.Bvid&&v.Title==post.Title&&v.State==0)&&
        directory.Seasons.Any(g=>g.Id==post.Collection&&g.Complete&&g.State==0);

    async Task MaintainCollectionsDuringUpload(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorDirectory directory,CreatorQueueItem uploading,NativeCreator.TransferMembership session,
        Task finished,CancellationToken ct){
        while(!finished.IsCompleted&&!closed&&slot==grant&&client==active&&session.Current){
            ct.ThrowIfCancellationRequested();
            var delay=reviewRefreshInterval;
            try{
                // A pending edit keeps its original receipt. Ordinary receipt
                // polling will not look for its replacement CID on its own.
                await ReadPendingEdit(active,owner,grant,ct,uploading);
                if(finished.IsCompleted||closed||slot!=grant||client!=active||!session.Current)return;
                _ = CheckHistoricalArchive(active,owner,grant,directory,ct);
                var targets=DueReviews(owner,grant,directory,uploading);
                if(targets.Length!=0){
                    var groups=targets.Select(p=>p.Collection).ToHashSet();
                    NativeDirectoryPrefetch? slice;
                    // Detach a completed read from the optional in-flight timeout.
                    // Cancellation of a later poll must not invalidate a good slice.
                    using(var read=CancellationTokenSource.CreateLinkedTokenSource(ct))
                        slice=await ReadTargets(active,owner,grant,directory,targets,groups,uploading.Episode,read.Token);
                    if(closed||slot!=grant||client!=active||!session.Current)return;
                    if(slice!=null)handoff.Remember(owner.Uid,slice,membershipChangedAt);
                    if(finished.IsCompleted||slice?.NeedsFullSync==true)return;
                    if(slice!=null){
                        var snapshot=slice.Directory;
                    // The upload retains its immutable directory. Do not park
                    // a verified third return in the UI handoff until after POST.
                    if(long.TryParse(uploading.Collection,out var season)&&
                        targets.Any(p=>p.Collection==season&&slice.Patches.TryGetValue(p.Aid,out var patch)&&
                            patch.Detail.State is -2 or -4)){
                        using var journal=new Store(RuntimePaths.Database);
                        var finals=journal.SeriesCommitTargets(owner.Uid,season,uploading.Episode)
                            .Where(p=>targets.Contains(p)&&slice.CheckedAids.Contains(p.Aid)).ToArray();
                        if(finals.Length>0&&active.ApplySeriesReturns(journal,owner,directory,slice,finals,ct)&&
                            journal.HasSeriesStop(owner.Uid,season)){
                            focusedLabel=" · 整部已停投，保留回执";
                            return;
                        }
                    }
                        var handled=new HashSet<long>();
                        foreach(var post in targets){
                            if(finished.IsCompleted||closed||!session.Current)return;
                            if(!slice.CheckedAids.Contains(post.Aid)||!slice.CheckedGroup(post.Collection)||
                                !CanMaintainDuringUpload(post,uploading,snapshot,owner.Uid,privateRead:true)||
                                !CanFollow(post.Aid,post.Collection,post.Episode)||!handled.Add(post.Collection))continue;
                            // A single validated view can authorize at most one
                            // change to each season, followed by a fresh read.
                            if(await MaintainReceipt(active,owner,grant,post,session,slice,ct)){
                                reviewNotBefore.Remove(post.Aid);
                                delay=TimeSpan.FromSeconds(1);
                            }
                        }
                        if(targets.Length==4)delay=TimeSpan.FromSeconds(2);
                    }
                }
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception ex)when(!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&ex is not OutOfMemoryException){
                if(closed||active!=client||slot!=grant||ct.IsCancellationRequested)return;
                // A secondary request or journal failure must not supersede
                // the main submission's result in TransferWithReviews.finally.
                try{
                    using var db=new Store(RuntimePaths.Database);
                    db.RecordCreatorIssue(new CreatorFlowIssue("上传期间定点核对稿件与合集"),ex,true);
                }catch(Exception logging)when(logging is not OutOfMemoryException){
                    System.Diagnostics.Trace.TraceError($"合集回查 {ex.GetType().Name}，事件记录 {logging.GetType().Name}");
                }
                reviewNote.Text="合集回查暂缓，保留回执，当前传输继续。";
            }
            using var delayStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            if(await Task.WhenAny(finished,Task.Delay(delay,delayStop.Token))==finished){
                delayStop.Cancel();return;
            }
        }
    }

    async Task<bool> MaintainReceipt(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,NativePost post,
        NativeCreator.TransferMembership session,NativeDirectoryPrefetch slice,CancellationToken ct){
        CheckTargetScope(active,owner,grant,ct);
        using var db=new Store(RuntimePaths.Database);
        if(!db.NativePosts(owner.Uid).Contains(post)||db.ManualSeasonExclusions(owner.Uid).Contains((post.Collection,post.Aid)))return false;
        lastFollowAttempt[(owner.Uid,post.Aid)]=DateTimeOffset.UtcNow;
        try{
            var message=await TrackMembershipWrite("上传期间回查合集",()=>Task.Run(
                ()=>session.Reconcile(RuntimePaths.Database,post,slice,ct),ct));
            if(closed||active!=client||slot!=grant||!session.Current)return false;
            if(message!=null)membershipAuditNote.Text=$"{post.Title} · {message}";
        }catch(Exception ex)when(!ct.IsCancellationRequested&&NativeCreator.RetryMembershipItem(ex)){
            recheckAfter[(owner.Uid,post.Aid)]=DateTimeOffset.UtcNow.AddSeconds(60);
            db.RecordCreatorIssue(new CreatorFlowIssue($"上传期间入集或核序 · 合集 {post.Collection} · AID {post.Aid}",0,post.Episode),ex,true);
        }finally{
            // A response may be lost after the application reserved the write.
            // Preserve that exact pending receipt and require a new read at handoff.
            if(!closed&&client==active&&slot==grant&&session.Current&&
                db.NativePosts(owner.Uid).SingleOrDefault(p=>p.Aid==post.Aid)!=post){
                handoff.Applied(owner.Uid,[post.Aid]);
                membershipChangedAt=DateTimeOffset.UtcNow;
                changedCollections.Add(post.Collection);
                RefreshMembershipViews(active,owner);
            }
        }
        var current=db.NativePosts(owner.Uid).SingleOrDefault(p=>p.Aid==post.Aid);
        return current!=null&&current!=post&&current.Stage=="等待排序";
    }
}
