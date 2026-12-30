namespace Xuji.Core;

internal sealed record LockReviewTarget(NativePost Post,NativeReview Review,NativeRepairItem? Historical=null);

public sealed partial class Store {
    // Inspection uses the full authorised watch list, not an upload position.
    // A missing collection never creates an upload or a replacement entitlement.
    internal LockReviewTarget[] LockChecks(long uid,CreatorDirectory data,NativeAutoSlot grant,
        IReadOnlySet<long> deferred,DateTimeOffset now){
        if(!grant.Continuous||!grant.ValidAt(now)||!NativeRepairPlan.Complete(data)||!grant.SameWorkflow(this,uid,now))return [];
        var locked=data.Videos.Where(v=>v.State==-4&&!deferred.Contains(v.Aid)).ToDictionary(v=>v.Aid);
        if(locked.Count==0)return [];
        var reviews=NativeReviews(uid).ToLookup(r=>r.Aid);
        var rows=new List<LockReviewTarget>();
        var removed=ManualSeasonExclusions(uid);
        var parked=ManualUploadQueue(uid).Where(q=>q.Removed).Select(q=>(q.Collection,q.Episode)).ToHashSet();
        foreach(var post in NativePosts(uid)){
            if(!locked.TryGetValue(post.Aid,out var listed)||post.Title!=listed.Title||post.Bvid!=listed.Bvid||
               post.Updated==default||post.Updated>=data.Captured||post.Stage is "已手动移出" or "手动移出待核"||
               removed.Contains((post.Collection,post.Aid))||parked.Contains((post.Collection.ToString(),post.Episode))||
               reviews[post.Aid].Take(2).ToArray() is not [var row]||row.Uid!=uid||row.Collection!=post.Collection||
               row.Episode!=post.Episode||row.Title!=post.Title||row.Bvid!=post.Bvid||row.Restricted||
               row.Action is not (NativeReview.Repair or NativeReview.First or NativeReview.Second)||
               row.PendingEdit!=null||row.ManualSource!=null||row.ReviewedRestart||row.RemovedSource!=null||
               !grant.AllowsReview(row)||grant.IsClaiming(row.Collection,row.Episode)||
               NativeReview.SubmissionForbidden(row.Reason)||!AutomaticReview(row,data))continue;
            rows.Add(new(post,row));
        }
        foreach(var target in HistoricalForPreparation(uid,data,grant,inspect:true)){
            if(!target.MissingLockProbe||!locked.ContainsKey(target.Original.Aid)||HistoricalEvidence(target)?.Due(now)==false||
               !grant.HasCollection(target.Collection)||grant.IsClaiming(target.Collection,target.Episode))continue;
            var keys=target.InspectionKeys();
            rows.Add(new(keys.Post,keys.Review,target));
        }
        // Each work takes one turn before a second episode from the same work.
        return rows.GroupBy(r=>r.Post.Collection)
            .SelectMany(g=>g.OrderBy(r=>r.Post.Episode).Select((item,round)=>(item,round)))
            .OrderBy(x=>x.round).ThenBy(x=>x.item.Post.Collection).Take(30).Select(x=>x.item).ToArray();
    }
}
