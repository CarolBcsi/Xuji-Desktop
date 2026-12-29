using System.Text.Json;

namespace Xuji.Core;

// One explicit choice under one particular series stop. Reaching the next
// series stop, submitting another AID, or changing the binding cannot turn
// this into an ordinary series, historical or fresh-upload permission.
internal sealed record SingleSplitGrant(NativeSeriesHold Hold,Guid Token){
    internal bool Identifies(NativeReview row)=>
        Token!=Guid.Empty&&Hold.Uid==row.Uid&&Hold.Collection==row.Collection&&row.Episode>0&&
        row.Aid==row.RestartAid&&row.Aid>0&&row is {Split:not null,WebOrigin:null,RemovedSource:null,BeforeRestart:{} prior}&&
        prior.Action is NativeReview.Stop or NativeReview.SexualHold&&
        (prior.Uid,prior.Collection,prior.Episode,prior.Aid,prior.Bvid)==
        (row.Uid,row.Collection,row.Episode,row.Aid,row.Bvid)&&
        (prior.Title==row.Title||row.Attempt==0&&row.SplitCaption is "简中" or "繁中" or "简繁"&&
            CreatorFreshProof.FormatTitle(prior.Title,row.SplitCaption)==row.Title);
    internal bool Matches(NativeReview row)=>Identifies(row)&&row is {
            CanSubmitRevision:true,Action:NativeReview.ReplacedAction,Edit:null,Input.Digest.Length:64}&&
        row.BeforeRestart!.Reason==row.Reason&&
        !NativeReview.SubmissionForbidden(row.Reason);
}

public sealed partial class Store {
    // Use a selective read. An active transfer and its later accepted receipt
    // continue to identify the very same choice, but cannot grant another Take.
    internal NativeReview[] SingleSplitRows(long uid,bool maintenance=false){
        if(uid<=0||!MigrationTable("native_series_holds")||!MigrationTable("native_reviews"))return [];
        var holds=NativeSeriesHolds(uid);
        if(holds.Length==0)return [];
        var candidates=new List<NativeReview>();
        using(var query=Cmd("""
            SELECT r.record FROM native_reviews r
            JOIN native_series_holds h ON h.uid=r.uid AND h.season=r.season AND h.active=1
            JOIN native_posts p ON p.uid=r.uid AND p.season=r.season AND p.ep=r.ep
            WHERE r.uid=$0 AND instr(r.record,'"SingleSplit":')>0
            """,uid))
        using(var reader=query.ExecuteReader()){
            while(reader.Read()){
                if(JsonSerializer.Deserialize<NativeReview>(reader.GetString(0)) is {SingleSplit:{} permit} row&&
                   permit.Identifies(row)&&holds.Contains(permit.Hold))candidates.Add(row);
            }
        }
        if(candidates.Count==0)return [];
        var pauses=Pauses().Where(p=>p.Paused).ToArray();
        if(pauses.Any(p=>p.Scope=="preparation"||p.Scope=="upload"&&!maintenance))return [];
        var subjects=NativeSubjectsFor(uid);
        var shows=Shows().ToLookup(s=>s.Season);
        var calendar=BangumiEntries().ToLookup(e=>e.Id);
        var posts=NativePosts(uid).ToLookup(p=>(p.Collection,p.Episode));
        var removed=ManualUploadQueue(uid).Where(m=>m.Removed).Select(m=>(m.Collection,m.Episode)).ToHashSet();
        var protectedAids=ProtectedForCleanup(uid);
        var excluded=ManualSeasonExclusions(uid);
        var allowed=new List<NativeReview>();
        foreach(var row in candidates){
            var hold=row.SingleSplit!.Hold;
            string collection=hold.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(hold.Uid!=uid||hold.Subject<=0||shows[collection].ToArray() is not [{Tracking:true,Download:true,Upload:false} show]||
               show.Id!=hold.Show||show.Site!=hold.Title||subjects.GetValueOrDefault(show.Id)!=hold.Subject||
               calendar[hold.Subject].ToArray() is not [var entry]||LocalOrdinal(show,entry) is not (>0 and var season)||
               pauses.Any(p=>p.Scope=="show"&&p.Key==show.Id)||IsShowRemoved(show.Id)||MigrationExcluded(show.Id)||
               removed.Contains((collection,row.Episode))||protectedAids.Contains(row.Aid)||excluded.Contains((row.Collection,row.Aid))||
               IsReviewBlocked(show.Id,season,row.Episode)||!ReceptionRule(show.Id,season).Includes(row.Episode)||
               posts[(row.Collection,row.Episode)].ToArray() is not [var post]||
               post.Title!=(post.Aid==row.Aid?row.Title:row.SubmittedTitle))continue;
            if(hold.Uid==uid&&row.SingleSplit.Matches(row.PendingEdit==null?row:row with{PendingEdit=null})&&
                FinalReceipt(post,row)||SingleSplitReceipt(row,post))allowed.Add(row);
        }
        return allowed.ToArray();
    }

    bool SingleSplitReceipt(NativeReview row,NativePost post){
        if(post.Aid==row.Aid)return row.Action is not (NativeReview.Stop or NativeReview.SexualHold)&&
            !NativeReview.SubmissionForbidden(row.Reason)&&ConfirmedSplitEdit(row,post)!=null;
        if(post.Title!=row.SubmittedTitle||row.Digest.Length!=64||post.Sha256!=row.Digest||row.PartList==null||
           PostedParts(post).Count!=1)return false;
        if(post.Aid==0)return post.Bvid==""&&post.Stage is "传输中" or "提交待核";
        return post.Aid>0&&NativeReviews(post.Uid).Any(r=>r.RestartAid==row.Aid&&ReceiptIdentityMatches(post,r)&&
            r.Action is not (NativeReview.Stop or NativeReview.SexualHold)&&!NativeReview.SubmissionForbidden(r.Reason)&&
            r.Replaces is {} link&&RefersTo(link,row)&&link.ShowId==row.SingleSplit!.Hold.Show&&link.Subject==row.SingleSplit.Hold.Subject);
    }
    // The confirmed edit consumes publication permission. Its archived
    // payload and manifest still prove which accepted post may be observed.
    ConfirmedEdit? ConfirmedSplitEdit(NativeReview row,NativePost post){
        if(row.Attempt!=0||row.Aid!=row.RestartAid||row.Split==null||row.PartList==null||row.PendingEdit!=null||
           !ReceiptIdentityMatches(post,row)||PartMembershipManifest(post) is not {Length:>0} manifest||
           OriginalEdits(row)?.FirstOrDefault(e=>e.Review.Aid==row.Aid) is not {} edit||
           edit.Review.Digest!=post.Sha256||edit.Review.SingleSplit!=row.SingleSplit||
           edit.Review.SubmittedTitle!=post.Title||edit.Review.SplitCaption!=row.SplitCaption||
           edit.Review.Split!=row.Split||edit.Review.PartList!=row.PartList||
           edit.Review.BeforeRestart!=row.BeforeRestart||edit.Review.Bvid!=row.Bvid||
           edit.Review.Action!=NativeReview.ReplacedAction||edit.Review.RestartAid!=row.RestartAid)return null;
        try{
            if(JsonSerializer.Deserialize<EpisodePart[]>(manifest) is not [{ } first,..] loaded||
               first.Sha256!=post.Sha256||loaded.Any(p=>p==null||p.UploadedCid<=0)||
               loaded.Select(p=>p.UploadedCid).Distinct().Count()!=loaded.Length||
               !loaded.Select(p=>p with{UploadedCid=0}).SequenceEqual(JsonSerializer.Deserialize<EpisodePart[]>(row.PartList)??[]))
                return null;
        }catch(JsonException){return null;}
        return edit;
    }
    internal bool SingleSplitAuthorized(long uid,NativeReview row)=>SingleSplitScope(uid,row,false);
    bool SingleSplitScope(long uid,NativeReview row,bool preparing)=>row.SingleSplit is {} permit&&row.Uid==uid&&
        permit.Matches(row)&&SingleSplitRows(uid,preparing).Contains(row)&&NativePosts(uid).Any(p=>
            p.Collection==row.Collection&&p.Episode==row.Episode&&(FinalReceipt(p,row)||p.Aid==0&&SingleSplitReceipt(row,p)));
    internal bool SingleSplitMembership(NativePost post,NativeAutoSlot grant)=>post.Aid>0&&
        SingleSplitRows(post.Uid,true).Any(r=>r.Collection==post.Collection&&r.Episode==post.Episode&&
            grant.TracksSelection(r)&&SingleSplitReceipt(r,post));
}
