using System.Text.Json;

namespace Xuji.Core;

internal sealed record SplitReturnRead(NativePost Post,NativeArchiveReadback? Detail){
    internal bool Deleted=>Detail==null;
    internal bool Matches(NativeReview row,NativeArchiveReadback actual)=>
        Detail is {} before&&before.Uid==row.Uid&&before.Aid==row.Aid&&before.Bvid==row.Bvid&&
        before.Title==row.Title&&actual.OwnerConfirmed&&!actual.ReviewPending&&actual.Uid==before.Uid&&
        actual.Aid==before.Aid&&actual.Bvid==before.Bvid&&actual.Title==before.Title&&actual.State==before.State&&
        actual.Category==before.Category&&actual.Copyright==before.Copyright&&actual.WebOrigin==before.WebOrigin&&
        actual.Status==before.Status&&actual.Explanation==before.Explanation&&actual.Parts==before.Parts&&
        actual.PartCids==before.PartCids&&actual.PartCids==row.SeriesRound?.Cids&&actual.Cid==null;
}

internal sealed partial class NativeAutoSlot {
    // This is an independent one-selection permit. Never pretend that the
    // previous archive was uneditable and never authorise its removal.
    sealed record SplitGrant(CreatorQueueItem Item,SplitReturnRead Read,DateTimeOffset Until);
    SplitGrant? splitGrant;
    internal void BeginSplitCheck()=>Interlocked.Exchange(ref splitGrant,null);
    internal void AllowSplitSubmission(CreatorQueueItem item,SplitReturnRead read){
        if(!Continuous||claiming!=null||!Includes(item)||item.Revision is not {NewSplitSubmission:true} row||
           row.Uid!=uid||read.Post.Uid!=uid||read.Post.Aid!=row.Aid||read.Post.Bvid!=row.Bvid||
           read.Post.Title!=row.Title||read.Post.Collection!=row.Collection||read.Post.Episode!=row.Episode||
           read.Post.Sha256!=row.SeriesRound!.Digest||item.Parts is not {Length:>1} parts||
           row.PartList!=JsonSerializer.Serialize(parts)||NativePartUpload.Issue(item,row.Digest)!=null||
           !read.Deleted&&!read.Matches(row,read.Detail!))throw Changed();
        Interlocked.Exchange(ref editUnavailable,null);
        Interlocked.Exchange(ref splitGrant,new(item,read,DateTimeOffset.UtcNow.AddMinutes(2)));
    }
    internal SplitReturnRead? SplitApproval(NativeReview row){
        if(!Continuous||row.Uid!=uid||!row.NewSplitSubmission||!ValidAt(DateTimeOffset.UtcNow)||
           Volatile.Read(ref splitGrant) is not {} proof||proof.Item.Revision!=row||
           (claiming==null?proof.Until<=DateTimeOffset.UtcNow:!ReferenceEquals(claiming,proof.Item)))return null;
        return proof.Read;
    }
    bool SelectedSplit(CreatorQueueItem item)=>item.Revision is {NewSplitSubmission:true} row&&
        ReferenceEquals(Volatile.Read(ref splitGrant)?.Item,item)&&SplitApproval(row)!=null;
    internal bool MaySubmitSplit(NativeReview row)=>row.NewSplitSubmission?SplitApproval(row)!=null:IsEditUnavailable(row);
}

public sealed partial class NativeCreator {
    async Task<bool> RecheckDeletedSplit(Store db,NativePost post,NativeReview row,CreatorDirectory directory,
        Func<bool> current,CancellationToken ct){
        if(!current()||Account is not {} account||account.Uid!=row.Uid)return false;
        var result=await ReadRemovedObservationAsync(post,ct,expectedCids:row.SeriesRound!.Cids);
        bool reviewedDeletion=result.VerifiedContentDeletion&&row.Reviewed is {Accepted:null,State:-100,Deletion:{} proof} reviewed&&
            proof.Post==post&&proof.Cids==row.SeriesRound.Cids&&reviewed.Matches(row)&&reviewed.Binds(row,post);
        if(!reviewedDeletion&&!result.OwnerDeletionOnly&&!result.ChangedSplitProtection)return false;
        if(!current()||!ReferenceEquals(Account,account)||!await RecheckRemovedOwner(row.Uid,ct)||
           !current()||!ReferenceEquals(Account,account))return false;
        ct.ThrowIfCancellationRequested();
        if(reviewedDeletion||result.OwnerDeletionOnly)return true;
        db.ProtectRemovedSplit(post,row,directory,result);
        return false;
    }
    internal async Task<SplitReturnRead?> ReadSplitReturnAsync(Store db,NativePost post,NativeReview row,
        CreatorDirectory directory,Func<bool> current,CancellationToken ct){
        if(!row.NewSplitSubmission||!current()||Account is not {} account||account.Uid!=row.Uid||
           !db.AuthorizedSeriesRevision(row)||!db.NativePosts(row.Uid).Contains(post)||
           !db.EligibleReview(row,directory)||db.RemovedCopyrightProtected(post))return null;
        bool Valid()=>current()&&ReferenceEquals(Account,account)&&db.NativePosts(row.Uid).Contains(post)&&
            db.AuthorizedSeriesRevision(row)&&!db.RemovedCopyrightProtected(post);
        if(db.ConfirmedRemovedSplit(post,row,directory)){
            if(!await RecheckDeletedSplit(db,post,row,directory,Valid,ct)||!Valid()||
               !db.ConfirmedRemovedSplit(post,row,directory))return null;
            return new(post,null);
        }
        if(directory.Videos.SingleOrDefault(v=>v.Aid==post.Aid) is not {} expected)return null;
        var detail=await ReadOwnArchiveAsync(post,ct);
        if(!Valid())return null;
        if(!db.SameReturnedFile(post,row,detail)||!Store.AllowsSplitCorrection(row,expected,detail)){
            db.RevokeChangedDecision(post,row,detail);
            RecordReturnHold(db,post,row,directory,expected,detail);
            return null;
        }
        if(row.ManualSource==null&&!db.NoteCorrectableSplit(post,row,directory,detail))return null;
        return new(post,detail);
    }

    async Task ConfirmSplitSubmission(Store db,CreatorQueueItem item,CreatorDirectory directory,
        NativeReview row,Action guard,CancellationToken ct){
        static ArchiveRefreshRequiredException Changed()=>new(context:"分 P 原稿、审核原因或本轮视频编号有变化，保留原档位重新核对");
        guard();
        if(item.ContinuousReview is not {} flow||!flow.Grant.OwnsClaim(item)||
           flow.Grant.SplitApproval(row) is not {} approval||!db.SeriesRevisionPermission(row)||
           !db.PreviousForCleanup(row.Uid).Contains(approval.Post)||!db.NativeReviews(row.Uid).Contains(row)||
           !NativeRepairPlan.Complete(directory))throw Changed();
        if(approval.Deleted){
            bool Current(){guard();return flow.Grant.SplitApproval(row)==approval;}
            if(!await ReadForArchiveGuard(()=>RecheckDeletedSplit(db,approval.Post,row,directory,Current,ct))||
               directory.Videos.Any(v=>v.Aid==row.Aid||v.Bvid==row.Bvid||v.Title==row.Title||v.Title==item.Title)||
               directory.Seasons.Any(s=>s.Members.Contains(row.Aid)))throw Changed();
        }else{
            var detail=await ReadForArchiveGuard(()=>ReadOwnArchiveAsync(approval.Post,ct));
            if(!approval.Matches(row,detail)||directory.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is not {} listed||
               !Store.AllowsSplitCorrection(row,listed,detail)){
                db.ObserveChangedSplit(approval.Post,row,directory,detail);
                throw Changed();
            }
        }
        guard();
        if(flow.Grant.SplitApproval(row)!=approval||!db.NativeReviews(row.Uid).Contains(row)||
           !db.SeriesRevisionPermission(row))throw Changed();
    }
}
