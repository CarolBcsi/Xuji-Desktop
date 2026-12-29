namespace Xuji.Core;

public sealed partial class Store {
    // The second render is attached to the first extension's review. The second
    // extension's own receipt carries the digest, not the file path. Walk the
    // accepted receipt links backwards; never search the media folders by title.
    static bool ReceiptIdentityMatches(NativePost post,NativeReview row)=>post.Uid==row.Uid&&post.Collection==row.Collection&&
        post.Episode==row.Episode&&post.Title==row.Title&&post.Aid==row.Aid&&post.Bvid==row.Bvid&&
        post.Aid>0&&post.Bvid is {Length:12}&&post.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
        post.Bvid.All(char.IsAsciiLetterOrDigit)&&ValidRevisionDigest(post.Sha256);
    static bool FinalReceipt(NativePost post,NativeReview row)=>post.Stage=="已受理"&&ReceiptIdentityMatches(post,row);
    // A previous public submission may already have advanced into collection
    // bookkeeping. Only a confirmed takedown can use that original as the
    // boundary of a new, explicitly approved source. Never count it as a failure.
    static bool RestartReceipt(NativePost post,NativeReview row)=>FinalReceipt(post,row)||
        post.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"&&ReceiptIdentityMatches(post,row)&&
        (row.RemovedOriginal&&row.Passed||row.RestoredRemoval&&row.PreviouslyPublic&&row.BeforeRestart?.Passed==true&&
            row.RemovedSource?.SubmittedDigest==post.Sha256);
    internal static bool ValidRevisionDigest(string? text)=>text is {Length:64}&&text.All(char.IsAsciiHexDigit);
    static bool RefersTo(NativeReplacementOrigin origin,NativeReview row)=>origin.Kind==null&&
        origin.Collection==row.Collection&&origin.Episode==row.Episode&&
        origin.OriginalAid==row.Aid&&origin.OriginalBvid==row.Bvid;
    static bool SameBinding(NativeReplacementOrigin a,NativeReplacementOrigin b)=>a.ShowId==b.ShowId&&
        a.Subject==b.Subject&&a.Season==b.Season&&a.Collection==b.Collection&&a.Episode==b.Episode;
    static bool SameRevisionRun(NativeReview a,NativeReview b)=>a.Uid==b.Uid&&a.Collection==b.Collection&&
        a.Episode==b.Episode&&a.RestartAid==b.RestartAid&&b.Aid!=a.RestartAid;

    // The active AID alone is insufficient. Earlier drafts may have changed
    // state while a later draft was under review. Check all visible versions.
    static bool ConsistentFinalDirectory(NativeReview row,NativePost post,NativeReview[] records,CreatorDirectory directory){
        if(directory.Captured<post.Updated||!NativeRepairPlan.Complete(directory))return false;
        var chain=records.Where(r=>r.Uid==row.Uid&&r.Collection==row.Collection&&r.Episode==row.Episode).ToArray();
        // Several reviewed CIDs can share this one visible archive. Prove
        // the number of attempts from its receipt chain in SecondDraft.
        if(chain.Count(r=>SameRevisionRun(row,r)&&r.Aid==row.Aid&&r.Bvid==row.Bvid)!=1||
           directory.Seasons.Any(s=>s.Id!=row.Collection&&s.Members.Any(a=>chain.Any(r=>r.Aid==a))))return false;
        foreach(var v in directory.Videos){
            if(v.Title!=row.Title&&!chain.Any(r=>r.Aid==v.Aid||r.Bvid==v.Bvid))continue;
            if(NativeReview.SubmissionForbidden(v.Reason)||
               chain.Where(r=>r.Aid==v.Aid&&r.Bvid==v.Bvid&&r.Title==v.Title).ToArray() is not [var match]||
               v.Title!=row.Title&&match.SubmittedTitle!=row.Title||
               v.State!=-2&&!(v.State==-4&&v.Reason==(match.Aid==row.Aid?row:match).Reason&&
                   (v.Reason.Contains("锁定")||v.Reason.Contains("鎖定"))))return false;
            if(NativeReview.SexualReason(v.Reason,(match.Aid==row.Aid?row:match).HadPublicReceipt)&&
               !(row.RestartAid>0&&match.Action==NativeReview.ReplacedAction&&match.CanEdit&&match.Reason==v.Reason)&&
               !(match.Reviewed is {Accepted:null} proof&&proof.Matches(match)&&match.Reason==v.Reason&&
                 row.Reviewed is {Accepted:not null} accepted&&accepted.Inspection==proof.Inspection&&
                 accepted.Hash==proof.Hash&&accepted.Binds(row,post)))return false;
        }
        return true;
    }

    NativeReview? SecondDraft(NativeReview row,NativePost current,NativeReview[] records,NativePost[] previous){
        if(row.Attempt!=2||!FinalReceipt(current,row)||OriginalEdits(row) is not {} edits)return null;
        var history=previous.Where(p=>p.Uid==row.Uid&&p.Collection==row.Collection&&p.Episode==row.Episode)
            .ToDictionary(p=>p.Aid);
        NativeReplacementOrigin? binding=null;
        bool Follows(NativeReview next,NativeReview prior){
            if(next.Aid==prior.Aid)return next.Bvid==prior.Bvid&&next.Replaces==prior.Replaces;
            if(next.Replaces is not {Kind:null,Subject:>0,Season:>0} link||string.IsNullOrWhiteSpace(link.ShowId)||
               !RefersTo(link,prior)||binding!=null&&!SameBinding(binding,link))return false;
            binding=link;
            return true;
        }
        if(PreviousRevision(current,row.Replaces,edits,records,history) is not (var second,var extended)||
           second is not {Attempt:1,Action:NativeReview.Second}||!FinalReceipt(extended,second)||!Follows(row,second)||
           PreviousRevision(extended,second.Replaces,edits,records,history) is not (var first,var original)||
           first is not {Attempt:0,Action:NativeReview.First}||!FinalReceipt(original,first)||!Follows(second,first)||
           !ValidRevisionDigest(second.Input?.Digest)||first.Input!=second.Input||second.Input==null||
           !ProgrammeQuality.MeetsMinimum(second.Input.Width,second.Input.Height)||
           first.Digest==second.Digest||second.Output==first.Output||!Path.IsPathFullyQualified(first.Output)||
           !Path.IsPathFullyQualified(second.Output)||!Path.IsPathFullyQualified(second.Input.File)||
           original.Sha256==first.Digest||original.Sha256==second.Digest)return null;
        var attempts=new[]{row,second,first};
        if(attempts.Any(r=>!SameRevisionRun(row,r)||r.Passed||r.Edit!=null||r.PendingEdit!=null||
           NativeReview.SubmissionForbidden(r.Reason)||NativeReview.SexualReason(r.Reason,r.HadPublicReceipt)))return null;
        var physical=attempts.DistinctBy(r=>r.Aid).ToArray();
        if(physical.Select(r=>r.Bvid).Distinct().Count()!=physical.Length)return null;
        // A repair of an earlier public submission begins a fresh round.
        // Prove the boundary instead of counting its prior rejections again.
        var preceding=edits.FirstOrDefault(e=>e.Review.Aid==first.Aid);
        if(preceding!=null||first.Replaces!=null){
            if(PreviousRevision(original,first.Replaces,edits,records,history) is not (var prior,var before)||
               !Follows(first,prior)||prior.Input!=first.Input)return null;
            if(prior.Passed&&prior.Action==NativeReview.Repair)return second;
            if(prior.Reviewed is {Accepted:null} approval&&approval.Matches(prior)&&approval.Binds(prior,before)&&
               first.Reviewed is {Accepted:not null} start&&start.Inspection==approval.Inspection&&start.Hash==approval.Hash&&
               start.Binds(first,original)&&first.Input?.Digest==approval.Hash&&first.Input.File==approval.File&&
               attempts.All(r=>r.Reviewed?.Inspection==approval.Inspection&&r.Reviewed.Hash==approval.Hash))
                return second;
            if(row.RestartAid<=0||prior.Aid!=row.RestartAid||prior.Action!=NativeReview.ReplacedAction||
               !prior.CanEdit||!RestartReceipt(before,prior))return null;
        }else if(row.RestartAid>0)return null;
        // A legacy final receipt may have a fourth, separately checked AID.
        var chain=records.Where(r=>SameRevisionRun(row,r)&&r.Attempt<=2).ToArray();
        return chain.Length==physical.Length&&physical.All(p=>chain.Count(r=>r.Aid==p.Aid&&r.Bvid==p.Bvid&&r.Title==p.Title)==1)
            ?second:null;
    }
    bool StopReceiptsConfirmed(NativeReview row,NativePost post,NativeReview[] records,NativePost[] history){
        if(row.HadPublicReceipt)return false;
        // The initial submission is attempt 0. A returned 2nd revision is
        // the third rejection. Verify its lineage, without reopening media.
        if(row.Attempt==2)return SecondDraft(row,post,records,history)!=null;
        // Older versions could already have sent a fourth copy.
        if(row.Attempt!=3||!FinalReceipt(post,row)||row.Replaces is not {Kind:null} origin||
            records.Where(r=>r.Uid==row.Uid&&RefersTo(origin,r)).ToArray() is not [var final]||
            !SameRevisionRun(row,final)||!final.LegacyFinalReceipt||final.Replaces is not {} link||!SameBinding(origin,link)||
            final.Title!=post.Title||final.Digest!=post.Sha256||final.Bvid==post.Bvid||final.Aid==post.Aid||
            history.Where(p=>FinalReceipt(p,final)).ToArray() is not [var prior]||
            SecondDraft(final,prior,records,history) is not {} draft)return false;
        // Once accepted, a later missing file cannot erase an actual review result.
        return draft.Output==final.Output&&draft.Digest==final.Digest&&draft.Input==final.Input;
    }
}
