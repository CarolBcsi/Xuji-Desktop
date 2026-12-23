namespace Xuji.Core;

public sealed partial class Store {
    // The full-flow picker may only select a managed, receipted revision for
    // the current account. Loose titles, manual edits and a missing original
    // without an explicit takedown record do not qualify.
    internal static bool AutomaticReview(NativeReview row,CreatorDirectory directory){
        if(!row.CanEdit||NativeReview.PlatformHold(row.Reason)||
           row.Action!=NativeReview.ReplacedAction&&NativeReview.SexualReason(row.Reason))return false;
        var matching=directory.Videos.Where(v=>v.Aid==row.Aid||v.Bvid==row.Bvid).Take(2).ToArray();
        if(matching.Length==0)return row.Action!=NativeReview.ReplacedAction&&
            row.Reason=="用户确认退回后已移除"&&!row.Restricted&&
            !directory.Videos.Any(v=>v.Bvid==row.Bvid)&&!directory.Seasons.Any(s=>s.Members.Contains(row.Aid));
        if(matching is not [var original]||original.Aid!=row.Aid||original.Title!=row.Title||
           original.Bvid!=row.Bvid||row.Observe(original.State,original.Reason)!=row)return false;
        if(row.Restricted)return NativeReview.TrafficAffected(original.State,original.Reason);
        if(original.State!=-2||row.Action!=NativeReview.ReplacedAction&&!NativeReview.NormalReturn(original.Reason))return false;
        return !directory.Seasons.Any(s=>s.Members.Contains(row.Aid));
    }
    internal IReadOnlySet<(long Collection,int Episode)> ReviewScope(long user,NativeAutoSlot permit,
        CreatorDirectory directory,bool includeRestricted){
        var live=NativePosts(user).Where(x=>x.Aid>0&&permit.HasCollection(x.Collection))
            .Select(x=>(x.Aid,x.Bvid,x.Title,x.Collection,x.Episode)).ToHashSet();
        return NativeReviews(user).Where(r=>live.Contains((r.Aid,r.Bvid,r.Title,r.Collection,r.Episode))&&
            (includeRestricted||!r.Restricted)&&AutomaticReview(r,directory))
            .Select(r=>(r.Collection,r.Episode)).ToHashSet();
    }
    internal CreatorQueueItem? ManagedRevision(long user,NativeAutoSlot permit,CreatorDirectory directory){
        var scope=ReviewScope(user,permit,directory,false);
        if(scope.Count==0)return null;
        var posts=NativePosts(user);
        var folder=NativeReviewMedia.OutputFolder(user);
        foreach(var row in NativeReviews(user).Where(r=>scope.Contains((r.Collection,r.Episode))&&
            r.CanSubmitRevision&&r.Output!=""&&r.Digest.Length==64&&r.Input?.Digest is {Length:64}).OrderBy(r=>r.Episode)){
            if(posts.SingleOrDefault(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title&&p.Collection==row.Collection&&
                p.Episode==row.Episode)==null||!AutomaticReview(row,directory)||
               row.Split==null&&!string.Equals(Path.GetDirectoryName(row.Output),folder,StringComparison.OrdinalIgnoreCase)||
               !File.Exists(row.Output))continue;
            EpisodePart[]? parts;
            try{parts=ReviewParts(row);}catch(InvalidDataException){continue;}
            var collection=row.Collection.ToString();
            var show=Shows().SingleOrDefault(s=>s.Season==collection);
            if(show==null||ReviewBlocks().Any(h=>h.Show==show.Id&&(h.Episode==0||h.Episode==row.Episode)))continue;
            var item=new CreatorQueueItem(0,collection,show.Site,row.Episode,row.Title,row.Output,
                "done","pending",false,false,false,false,null,true){Revision=row,Parts=parts};
            if(!permit.Includes(item))continue;
            var check=RevisionDirectory(user,directory,row.Collection);
            if(CreatorDirectoryPlan.Evaluate(check,item,aliases:NativeAlias.For(this,collection)).Action=="已匹配")
                return item;
        }
        return null;
    }
}
