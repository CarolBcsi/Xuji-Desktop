using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A private target read can wake local preparation. It cannot replace
    // the uploader's directory, authorize a new transfer or renew the age
    // of a different episode. Discard it on login, grant or snapshot change.
    sealed record ReadyReturn(NativeCreator Client,NativeIdentity Owner,NativeAutoSlot Permit,
        CreatorDirectory Baseline,CreatorDirectory Verified,NativePost Post,NativeReview Review,DateTimeOffset Read);
    readonly Dictionary<long,ReadyReturn> transferReturns=[];
    readonly HashSet<RenderLane> returnsDue=[];
    Dictionary<long,ReadyReturn> LocalReturns(NativeIdentity owner,NativeAutoSlot grant,CreatorDirectory directory){
        var now=DateTimeOffset.UtcNow;
        foreach(var (aid,evidence) in transferReturns.ToArray())
            if(!ReferenceEquals(client,evidence.Client)||!ReferenceEquals(owner,evidence.Owner)||
                grant!=evidence.Permit||!ReferenceEquals(evidence.Baseline,directory)||
                now<evidence.Read||now-evidence.Read>TimeSpan.FromMinutes(5))transferReturns.Remove(aid);
        return new(transferReturns);
    }

    bool ApplyReturnsDuringTransfer(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorDirectory directory,CreatorQueueItem uploading,NativeDirectoryPrefetch slice,NativePost[] targets,
        CancellationToken ct){
        if(closed||active!=client||slot!=grant||!ReferenceEquals(owner,active.Account)||
            !ReferenceEquals(directory,active.Directory)||!slice.Recent||slice.NeedsFullSync)return false;
        var same=long.TryParse(uploading.Collection,out var season);
        var checkedPosts=targets.Where(p=>p.Uid==owner.Uid&&p.Stage=="已受理"&&
            slice.CheckedGroup(p.Collection)&&slice.ReturnDetails.ContainsKey(p.Aid)&&
            grant.CoversEpisode(p.Collection,p.Episode)&&!grant.IsClaiming(p.Collection,p.Episode)&&
            !UploadingEpisode(uploading,p.Collection,p.Episode)).ToArray();
        if(checkedPosts.Length==0)return false;
        using var db=new Store(RuntimePaths.Database);
        if(!grant.SameWorkflow(db,owner.Uid,DateTimeOffset.UtcNow))return false;
        var reviews=db.NativeReviews(owner.Uid).ToDictionary(r=>r.Aid);
        var observed=checkedPosts.Where(p=>reviews.TryGetValue(p.Aid,out var prior)&&
            db.MatchesReturnedFile(p,prior,slice.ReturnDetails[p.Aid])).ToArray();
        if(observed.Length==0)return false;
        ct.ThrowIfCancellationRequested();
        _=active.ApplySeriesReturns(db,owner,directory,slice,observed,ct);
        var snapshot=slice.Directory;
        var current=db.NativeReviews(owner.Uid).ToDictionary(r=>r.Aid);
        bool changed=false;
        foreach(var p in observed){
            if(!current.TryGetValue(p.Aid,out var row)||reviews[p.Aid]==row)continue;
            changed=true;
            if(!grant.AllowsReview(row)||!Store.AutomaticReview(row,snapshot)||!db.RevisionPreparationCurrent(row)||
                db.HasSeriesStop(owner.Uid,p.Collection)||row.Output.Length!=0)continue;
            transferReturns[p.Aid]=new(active,owner,grant,directory,snapshot,p,row,slice.Started);
            returnsDue.Add(LaneFor(row));
        }
        if(changed){
            UpdateReviews(db,owner.Uid);
            renderReady=true;
            if(returnsDue.Count!=0)BeginParallelReview(grant,owner,uploading);
        }
        return same&&db.HasSeriesStop(owner.Uid,season);
    }
}
