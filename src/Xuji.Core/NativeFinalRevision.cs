namespace Xuji.Core;

public sealed partial class Store {
    // The second render is attached to the first extension's review. The second
    // extension's own receipt carries the digest, not the file path. Walk the
    // accepted receipt links backwards; never search the media folders by title.
    static bool FinalReceipt(NativePost post,NativeReview row)=>post.Uid==row.Uid&&post.Collection==row.Collection&&
        post.Episode==row.Episode&&post.Title==row.Title&&post.Aid==row.Aid&&post.Bvid==row.Bvid&&
        post.Aid>0&&post.Bvid is {Length:12}&&post.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
        post.Bvid.All(char.IsAsciiLetterOrDigit)&&post.Stage=="已受理"&&ValidRevisionDigest(post.Sha256);
    static bool ValidRevisionDigest(string? text)=>text is {Length:64}&&text.All(char.IsAsciiHexDigit);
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
        if(chain.Count(r=>SameRevisionRun(row,r))!=row.Attempt+1||
           directory.Seasons.Any(s=>s.Members.Any(a=>chain.Any(r=>r.Aid==a))))return false;
        foreach(var v in directory.Videos){
            if(v.Title!=row.Title&&!chain.Any(r=>r.Aid==v.Aid||r.Bvid==v.Bvid))continue;
            if(v.Title!=row.Title||v.State!=-2||NativeReview.PlatformHold(v.Reason)||
               chain.Where(r=>r.Aid==v.Aid&&r.Bvid==v.Bvid&&r.Title==v.Title).ToArray() is not [var match])return false;
            if(NativeReview.SexualReason(v.Reason)&&!(row.RestartAid>0&&match.Action==NativeReview.ReplacedAction&&
               match.CanEdit&&match.Reason==v.Reason))return false;
        }
        return true;
    }

    static NativeReview? SecondDraft(NativeReview row,NativePost current,NativeReview[] records,NativePost[] previous){
        if(row.Attempt!=2||row.Passed||row.Edit!=null||!NativeReview.NormalReturn(row.Reason)||
            row.Replaces is not {Kind:null,Subject:>0,Season:>0} link||string.IsNullOrWhiteSpace(link.ShowId)||
            !FinalReceipt(current,row))return null;
        var chain=records.Where(r=>SameRevisionRun(row,r)).ToArray();
        if(chain.Any(r=>r.Passed||r.Title!=row.Title||r.Edit!=null)||chain.Select(r=>r.Bvid).Distinct().Count()!=chain.Length||
            chain.Where(r=>RefersTo(link,r)).ToArray() is not [{Attempt:1,Action:NativeReview.Second,Replaces:{Kind:null} start} second]||
            !SameBinding(link,start)||chain.Where(r=>RefersTo(start,r)).ToArray() is not
                [{Attempt:0,Action:NativeReview.First} first]||
            !NativeReview.NormalReturn(first.Reason)||!NativeReview.NormalReturn(second.Reason)||
            !ValidRevisionDigest(second.Input?.Digest)||first.Input!=second.Input||second.Input==null||
            !ProgrammeQuality.MeetsMinimum(second.Input.Width,second.Input.Height)||
            second.Digest!=current.Sha256||first.Digest==second.Digest||second.Output==first.Output||
            !Path.IsPathFullyQualified(second.Output)||!Path.IsPathFullyQualified(second.Input.File))return null;
        var prior=previous.Where(p=>p.Uid==row.Uid&&p.Collection==row.Collection&&p.Episode==row.Episode).ToArray();
        if(prior.Where(p=>FinalReceipt(p,first)).ToArray() is not [var original]||
            prior.Where(p=>FinalReceipt(p,second)).ToArray() is not [var extended]||
            extended.Sha256!=first.Digest||original.Sha256==first.Digest||original.Sha256==second.Digest)return null;
        if(row.RestartAid==0){if(first.Replaces!=null)return null;}
        else if(first.Replaces is not {Kind:null} restart||restart.OriginalAid!=row.RestartAid||!SameBinding(restart,start)||
                records.Where(r=>r.Uid==row.Uid&&RefersTo(restart,r)).ToArray() is not [{Action:NativeReview.ReplacedAction} old]||
                !old.CanEdit||old.Digest!=original.Sha256||old.Input!=first.Input||old.Title!=first.Title||
                prior.Count(p=>FinalReceipt(p,old))!=1)return null;
        return second;
    }
    static bool StopReceiptsConfirmed(NativeReview row,NativePost post,NativeReview[] records,NativePost[] history){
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
