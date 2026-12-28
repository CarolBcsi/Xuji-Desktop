namespace Xuji.Core;

// Thrown only on the pre-registration side of a new POST. Never use a
// change in permission to infer the outcome of an already registered POST.
internal sealed class SeriesPostingStopped(long uid,long collection):Exception("整部已停投，本次不再提交。"){
    internal long Uid=>uid;
    internal long Collection=>collection;
}

public sealed partial class Store {
    internal bool HasSeriesStop(long uid,long collection){
        if(!MigrationTable("native_series_holds"))return false;
        using var q=Cmd("SELECT 1 FROM native_series_holds WHERE uid=$0 AND season=$1 AND active=1 LIMIT 1",uid,collection);
        return q.ExecuteScalar()!=null;
    }
    internal void RequireSeriesOpen(long uid,long collection){
        if(HasSeriesStop(uid,collection))throw new SeriesPostingStopped(uid,collection);
    }

    // The stop itself is still decided exclusively by ObserveReviews and
    // TryHoldSeries, including proof of every final submission. This list
    // only decides whether to spend an extra read before a write.
    internal NativePost[] SeriesCommitTargets(long uid,long collection,int uploading){
        var posts=NativePosts(uid).Where(p=>p.Collection==collection&&p.Episode!=uploading&&
            p.Stage=="已受理"&&p.Aid>0).ToDictionary(p=>p.Aid);
        if(posts.Count<3||!MigrationTable("native_reviews")||
            Shows().Where(s=>s.Season==collection.ToString()).ToArray() is not [{Upload:true} owner])return [];
        var current=CurrentSeriesRound(uid,collection,owner.Id,posts)??
            throw new ArchiveRefreshRequiredException(context:"同番当前稿件与审核记录不一致");
        var rows=current.Where(r=>TerminalAttempt(r)&&
            !r.HadPublicReceipt&&r.PendingEdit==null&&r.Action!=NativeReview.SexualHold).ToArray();
        if(rows.DistinctBy(r=>r.Episode).Count()<3)return [];
        return rows.Where(r=>r.Action!=NativeReview.Stop).Select(r=>posts[r.Aid]).ToArray();
    }
}

public sealed partial class NativeCreator {
    // Validate the private read without adopting its directory or changing
    // the clock of any unqueried row. Only the checked final attempts can
    // affect the transaction. A stale read must never undo a newer edit.
    internal bool ApplySeriesReturns(Store db,NativeIdentity user,CreatorDirectory source,
        NativeDirectoryPrefetch read,NativePost[] targets,CancellationToken ct){
        if(!ReferenceEquals(Account,user)||!ReferenceEquals(Directory,source)||
            !read.Owns(prefetchOwner,user)||!read.FreshFor(source,ct)||
            CurrentReadback is {} newer&&read.Started<=newer.At)return false;
        var view=read.Directory;
        var returns=new List<NativePost>();
        foreach(var p in targets){
            if(p.Uid!=user.Uid||!read.Patches.TryGetValue(p.Aid,out var patch)||
               !read.CheckedGroup(p.Collection)||patch.Collection!=p.Collection||
               patch.Detail.Aid!=p.Aid||patch.Detail.Title!=p.Title||patch.Detail.Bvid!=p.Bvid||
               !view.Videos.Any(v=>v.Aid==p.Aid&&v.Bvid==p.Bvid&&v.Title==p.Title&&
                   v.State==patch.Detail.State&&v.Reason==ArchiveReason(patch.Detail.Status,patch.Detail.Reason))||
               p.Updated>read.Started||detailPages.GetValueOrDefault(p.Aid)>patch.Page)return false;
            if(patch.Detail.State is not (-2 or -4))continue;
            if(!NativeTrafficEdit.ReturnLabel(patch.Detail.State,patch.Detail.Status)||
               NativeTrafficEdit.StillProcessing(patch.Detail.Reason)||view.Captured<p.Updated)return false;
            returns.Add(p);
        }
        if(returns.Count==0)return true;
        ct.ThrowIfCancellationRequested();
        db.ObserveReviews(user.Uid,view,checkedAids:returns.Select(p=>p.Aid).ToHashSet(),transferTargets:returns);
        var current=db.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
        return returns.All(p=>current.TryGetValue(p.Aid,out var row)&&
            (row.Action is NativeReview.Stop or NativeReview.SexualHold||row.HadPublicReceipt));
    }

    internal async Task CheckSeriesBeforeCommit(Store db,long uid,long collection,int episode,CancellationToken ct){
        db.RequireSeriesOpen(uid,collection);
        var targets=db.SeriesCommitTargets(uid,collection,episode);
        if(targets.Length==0)return;
        if(Account is not {} user||user.Uid!=uid||Directory is not {} source)
            throw new ArchiveRefreshRequiredException(context:"整部停投回执归属待核");
        foreach(var batch in targets.Chunk(4)){
            ct.ThrowIfCancellationRequested();
            var read=await PrefetchDirectoryAsync(source,uid,new HashSet<long>{collection},batch,null,ct);
            if(!ApplySeriesReturns(db,user,source,read,batch,ct))
                throw new ArchiveRefreshRequiredException(context:"同番末次审核状态或合集归属待核");
            db.RequireSeriesOpen(uid,collection);
        }
    }
}
