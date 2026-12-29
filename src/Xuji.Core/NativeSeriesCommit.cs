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

    // Only observe a first decision for the exact local receipt. A hidden
    // member, prior rejection, pending change or edit proposal cannot be
    // overwritten from an older transfer monitor.
    internal static bool AwaitingReturn(NativeReview? row)=>row is
        {Action:"待回查" or "编辑已受理",Passed:false,PendingEdit:null,Edit:null,Reason:"",Output:"",Digest:""};

    internal bool MatchesReturnedFile(NativePost post,NativeReview row,NativeArchiveReadback detail){
        if(!ReceiptIdentityMatches(post,row)||post.Uid!=detail.Uid||post.Bvid!=detail.Bvid||
           post.Title!=detail.Title||post.Aid!=detail.Aid||!detail.OwnerConfirmed||detail.ReviewPending||
           detail.State is not (-2 or -4)||!AwaitingReturn(row))return false;
        if(row.SeriesRound is {} round)
            return round.Digest==post.Sha256&&detail.PartCids==round.Cids&&detail.Parts>1&&detail.Cid==null&&
                PriorSeriesParts(post,row)?.Length==detail.Parts;
        if(detail.Parts!=1||detail.Cid is not >0||detail.PartCids!=null||HasSeriesReservation(post))return false;
        if(row.Action!="编辑已受理")return true;
        if(!MigrationTable("native_edit_history"))return false;
        using var q=Cmd("""
            SELECT cid FROM native_edit_history WHERE uid=$0 AND season=$1 AND ep=$2 AND aid=$3
            ORDER BY rowid DESC LIMIT 1
            """,row.Uid,row.Collection,row.Episode,row.Aid);
        return q.ExecuteScalar() is long id&&id==detail.Cid;
    }

    // Spending an extra request immediately before submission is justified
    // when a *specific* response could change the whole series. Terminal
    // split and copyright evidence have independent counting rules.
    internal NativePost[] SeriesCommitTargets(long uid,long collection,int uploading){
        var posts=NativePosts(uid).Where(p=>p.Collection==collection&&p.Episode!=uploading&&
            p.Stage=="已受理"&&p.Aid>0).ToDictionary(p=>p.Aid);
        if(posts.Count==0||!MigrationTable("native_reviews")||
            Shows().Where(s=>s.Season==collection.ToString()).ToArray() is not [{Upload:true} owner])return [];
        var current=CurrentSeriesRound(uid,collection,owner.Id,posts)??
            throw new ArchiveRefreshRequiredException(context:"同番当前稿件与审核记录不一致");
        var finals=current.Where(r=>r is {Attempt:3,SeriesRound.Level:3,HadPublicReceipt:false,PendingEdit:null,
            Edit:null,SingleSplit:null}&&(r.Action==NativeReview.Stop||AwaitingReturn(r))).ToArray();
        var targets=new HashSet<long>();
        if(finals.DistinctBy(r=>r.Episode).Count()>=3)
            foreach(var row in finals.Where(AwaitingReturn))targets.Add(row.Aid);
        if(MigrationTable("native_copyright_returns")&&
           NativeSubjectsFor(uid).GetValueOrDefault(owner.Id) is >0 and var subject&&
           BangumiFor(owner.Id)==subject&&BangumiEntries().SingleOrDefault(e=>e.Id==subject) is {} entry&&
           LocalOrdinal(owner,entry) is >0 and var ordinal&&ActiveSeriesSplit(uid,owner.Id,subject,collection)==null){
            var counted=CopyrightEpisodes(uid,owner.Id,subject,ordinal,collection).ToHashSet();
            if(counted.Count>=2)foreach(var row in current)
                if(AwaitingReturn(row)&&!counted.Contains(row.Episode))targets.Add(row.Aid);
        }
        return targets.Select(a=>posts[a]).OrderBy(p=>p.Updated).ToArray();
    }
}

public sealed partial class NativeCreator {
    // Validate the private read without adopting its directory or changing
    // the clock of any unqueried row. Only the checked accepted AIDs can
    // affect the transaction. A stale read must never undo a newer edit.
    internal bool ApplySeriesReturns(Store db,NativeIdentity user,CreatorDirectory source,
        NativeDirectoryPrefetch read,NativePost[] targets,CancellationToken ct){
        if(!ReferenceEquals(Account,user)||!ReferenceEquals(Directory,source)||
            !read.Owns(prefetchOwner,user)||!read.FreshFor(source,ct)||
            CurrentReadback is {} newer&&read.Started<=newer.At)return false;
        var view=read.Directory;
        var returns=new List<NativePost>();
        var rows=db.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
        foreach(var p in targets){
            if(p.Uid!=user.Uid||!read.Patches.TryGetValue(p.Aid,out var patch)||
               !read.CheckedGroup(p.Collection)||patch.Collection!=p.Collection||
               patch.Detail.Aid!=p.Aid||patch.Detail.Title!=p.Title||patch.Detail.Bvid!=p.Bvid||
               !view.Videos.Any(v=>v.Aid==p.Aid&&v.Bvid==p.Bvid&&v.Title==p.Title&&
                   v.State==patch.Detail.State&&v.Reason==ArchiveReason(patch.Detail.Status,patch.Detail.Reason))||
               p.Updated>read.Started||detailPages.GetValueOrDefault(p.Aid)>patch.Page)return false;
            if(patch.Detail.State is not (-2 or -4))continue;
            if(!NativeTrafficEdit.ReturnLabel(patch.Detail.State,patch.Detail.Status)||
               NativeTrafficEdit.StillProcessing(patch.Detail.Reason)||p.Updated>=read.Started||
               !read.ReturnDetails.TryGetValue(p.Aid,out var detail)||detail.State!=patch.Detail.State||
               ArchiveReason(detail.Status,detail.Explanation)!=ArchiveReason(patch.Detail.Status,patch.Detail.Reason)||
               !rows.TryGetValue(p.Aid,out var prior)||!db.MatchesReturnedFile(p,prior,detail))return false;
            returns.Add(p);
        }
        if(returns.Count==0)return true;
        ct.ThrowIfCancellationRequested();
        db.ObserveReviews(user.Uid,view,checkedAids:returns.Select(p=>p.Aid).ToHashSet(),transferTargets:returns,transferRead:read);
        var current=db.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
        return returns.All(p=>current.TryGetValue(p.Aid,out var row)&&!Store.AwaitingReturn(row)&&
            row.PendingEdit==null&&row.Bvid==p.Bvid&&row.Title==p.Title&&row.Collection==p.Collection&&
            row.Episode==p.Episode&&(row.Action is NativeReview.Stop or NativeReview.SexualHold||row.HadPublicReceipt||
                row.CanEdit||NativeTrafficEdit.RestrictedReason(row.Reason)));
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
