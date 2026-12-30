namespace Xuji.Core;

// A missing list entry, a cached complaint or a preview by itself must
// never authorise a replacement. Bind the owner's explicit -100 response
// to the existing post, complete old CID list and exact held source.
internal sealed record MosaicRemoval(NativePost Post,string Cids,DateTimeOffset Checked){
    internal bool Current(PostingHold item,CreatorDirectory directory){
        var now=DateTimeOffset.UtcNow;
        return Checked<=now&&Checked>=now.AddMinutes(-5)&&Checked>=directory.Captured&&
            Post==item.Receipt&&item.Review is {SeriesRound:{} round}&&round.Cids==Cids&&
            Post.Updated<directory.Captured&&directory.Captured>=now.AddMinutes(-40);
    }
}

public sealed partial class NativeCreator {
    internal async Task<MosaicRemoval> VerifyMosaicRemovalAsync(PostingHold item,CancellationToken ct){
        if(Account is not {} who||item.Receipt is not {} post||post.Uid!=who.Uid||
           item.Review is not {Action:NativeReview.SexualHold,SeriesRound:{Cids:{Length:>0} cids}} prior||
           prior.Aid!=post.Aid||prior.Bvid!=post.Bvid||prior.Uid!=who.Uid||!item.RequiresManualCheck||
           !item.SeriesEnabled||item.Policy==null||item.CheckBlock.Length>0)
            throw new InvalidDataException("本集缺少原分 P 或停投记录，未换片。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        var read=await ReadRemovedObservationAsync(post,limit.Token,expectedCids:cids);
        if(!read.VerifiedContentDeletion||!ReferenceEquals(Account,who)||
            !await RecheckRemovedOwner(who.Uid,limit.Token)||!ReferenceEquals(Account,who))
            throw new InvalidDataException("未核实原稿已删除且仅有原内容退回。请核对本人稿件，保留停投。");
        limit.Token.ThrowIfCancellationRequested();
        return new(post,cids,DateTimeOffset.UtcNow);
    }
}

public sealed partial class Store {
    static bool MosaicTargetClear(NativePost post,CreatorDirectory directory)=>
        NativeRepairPlan.Complete(directory)&&directory.Captured>post.Updated&&
        directory.Captured<=DateTimeOffset.UtcNow&&directory.Captured>=DateTimeOffset.UtcNow.AddMinutes(-40)&&
        !directory.Videos.Any(v=>v.Aid==post.Aid||v.Bvid==post.Bvid||v.Title==post.Title)&&
        !directory.Seasons.Any(s=>s.Members.Contains(post.Aid))&&
        directory.Seasons.Where(s=>s.Id==post.Collection).ToArray() is [{Complete:true,State:0} group]&&
        group.Count==group.Members.Length;

    bool ConflictingRemoval(NativePost post){
        if(RemovedCopyrightProtected(post))return true;
        if(!MigrationTable("native_missing_receipts"))return false;
        if(!HasRemovalColumn("diagnostic"))return true;
        using var prior=Cmd("""
            SELECT 1 FROM native_missing_receipts WHERE uid=$0 AND aid=$1 AND result='Protected'
               AND diagnostic NOT IN ('Sexual','RetainedParts','RemovedSplitReturn')
            """,post.Uid,post.Aid);
        return prior.ExecuteScalar()!=null;
    }

    bool ReviewedRemovalAllowed(PostingHold item,CreatorDirectory directory,MosaicRemoval proof){
        if(!item.SeriesEnabled||!item.RequiresManualCheck||item.Policy==null||!proof.Current(item,directory)||
           item.Review is not {Action:NativeReview.SexualHold,SeriesRound:{} round,PendingEdit:null,Edit:null,
                ManualSource:null,SingleSplit:null,BeforeRestart:null,WebOrigin:null,Reviewed:null} row||
           row.Uid!=proof.Post.Uid||row.Aid!=proof.Post.Aid||round.Show!=item.ShowId||round.Subject!=item.Subject||
           !ReceiptIdentityMatches(proof.Post,row)||ConflictingRemoval(proof.Post)||
           !NativeReview.SexualReason(row.Reason,row.HadPublicReceipt)||NativeReview.SubmissionForbidden(row.Reason)||
           NativeTrafficEdit.RestrictedReason(row.Reason)||!MosaicTargetClear(proof.Post,directory)||
           PriorSeriesParts(proof.Post,row)==null||!RemovedSplitTargetClear(proof.Post,row,round,directory))return false;
        return ReviewedEpisodeAllowed(row.Uid,item.ShowId,item.Subject,round.Season,item.Collection,item.Episode,row.Aid)&&
            EffectiveEpisodeSplit(row.Uid,item.ShowId,item.Subject,round.Season,item.Collection,item.Episode)==item.Policy;
    }

    // Archived proof is not a permit to publish. Read the original again
    // immediately before claiming and once more just before submission.
    bool ReviewedRemovedSplit(NativePost post,NativeReview row,CreatorDirectory directory){
        if(row is not {NewSplitSubmission:true,ManualSource:{HeldState:-100} manual,
                Reviewed:{Accepted:null,State:-100,Deletion:{} proof} review,SeriesRound:{} round}||
           post!=proof.Post||!review.Matches(row)||!review.Binds(row,post)||
           !MosaicTargetClear(post,directory)||!ReceiptIdentityMatches(post,row)||
           !SeriesPolicyMatches(row,manual.Accepted(round,round.Digest,round.Cids))||
           ConflictingRemoval(post)||PriorSeriesParts(post,row)==null||
           !NativeReviews(row.Uid).Contains(row)||!RemovedSplitTargetClear(post,row,round,directory))return false;
        return ReviewedEpisodeAllowed(row.Uid,round.Show,round.Subject,round.Season,row.Collection,row.Episode,row.Aid);
    }
}
