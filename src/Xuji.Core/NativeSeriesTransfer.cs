namespace Xuji.Core;

// The foreground dispatcher owns all final POSTs. A second claim may only
// stream a verified whole-series cut, then park with every input still pinned.
internal sealed class NativeSeriesTransfer {
    readonly TaskCompletionSource turn=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Action ready;
    int waiting,started;
    internal CreatorQueueItem Item{get;}
    internal SeriesPartRequest Request{get;}
    internal NativeSeriesTransfer(SeriesPartRequest request,EpisodePart[] parts,Action onReady){
        Request=request;
        ready=onReady;
        Item=NativePartUpload.Freeze(request.Item with{
            File=parts[0].File,Fresh=null,Parts=parts,PartOrigins=[request.Item],PreparedSeriesToken=request.Token
        });
    }
    internal bool Waiting=>Volatile.Read(ref waiting)!=0&&!turn.Task.IsCompleted;
    internal bool Committing=>turn.Task.IsCompletedSuccessfully;
    internal bool Conflicts(CreatorQueueItem row)=>Item.Title==row.Title||
        Item.Collection==row.Collection&&Item.Episode==row.Episode||
        string.Equals(Request.Item.File,row.File,StringComparison.OrdinalIgnoreCase)||
        Item.Parts!.Any(p=>string.Equals(p.File,row.File,StringComparison.OrdinalIgnoreCase)||
            p.Sha256==NativePartUpload.ReceiptDigest(row));
    internal void Start(){
        if(Interlocked.Exchange(ref started,1)!=0||turn.Task.IsCompleted)
            throw new InvalidOperationException("分 P 传输已经领取或取消。");
    }
    internal async Task AwaitCommit(CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(Volatile.Read(ref started)!=1||Interlocked.Exchange(ref waiting,1)!=0)
            throw new InvalidOperationException("分 P 传输未领取或已排队。");
        try{
            ready();
            await turn.Task.WaitAsync(TimeSpan.FromMinutes(45),ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }finally{Volatile.Write(ref waiting,0);}
    }
    internal bool Release()=>Waiting&&turn.TrySetResult();
    internal void Cancel()=>turn.TrySetCanceled();
}

internal sealed partial class NativeAutoSlot {
    NativeSeriesTransfer? parallelSeries;
    internal NativeSeriesTransfer? ParallelClaimFor(CreatorQueueItem item)=>
        Volatile.Read(ref parallelSeries) is {} staged&&MatchesClaim(item,staged.Item)?staged:null;
    internal NativeSeriesTransfer StageSeries(Store db,long user,SeriesPartRequest request,
        PreparedSeriesParts batch,NativeCategory selected,Action ready){
        var now=DateTimeOffset.UtcNow;
        var row=request.Item;
        if(user!=uid||request.Uid!=uid||!Continuous||category!=selected||!selected.Animation||
           !SameScope(db,user,now)||db.PostingHoldActive(user,now)||!request.Allowed(db,this)||
           !batch.Request.Same(request)||!batch.AvailableFor(PreparedSeries)||!batch.Current(db)||
           row is not {Enabled:true,Replacement:false,Review:false,HasReceipt:false,Upload:"pending",Render:"done",Throttled:false}||
           row.RetryAt>now||row.ContinuousReview!=null||row.LinkedGrant!=null)throw Changed();
        var cut=new NativeSeriesTransfer(request,batch.Parts,ready);
        if(NativePartUpload.Issue(cut.Item,cut.Item.Parts![0].Sha256)!=null)throw Changed();
        lock(accepted){
            if(!ValidAt(DateTimeOffset.UtcNow)||parallelSeries!=null||claiming is {} current&&cut.Conflicts(current))throw Changed();
            Volatile.Write(ref parallelSeries,cut);
        }
        return cut;
    }
    internal bool AllowSeriesCommit(NativeSeriesTransfer transfer){
        lock(accepted)return ValidAt(DateTimeOffset.UtcNow)&&claiming==null&&
            ReferenceEquals(transfer,parallelSeries)&&transfer.Release();
    }
    internal void FinishSeries(Store db,NativeSeriesTransfer transfer,NativePost post){
        var item=transfer.Item;
        if(!Active(db,post.Uid,DateTimeOffset.UtcNow)||post.Uid!=uid||post.Aid<=0||post.Stage!="已受理"||
           post.Collection!=transfer.Request.Collection||post.Episode!=item.Episode||
           post.Title!=item.Title||post.Sha256!=NativePartUpload.ReceiptDigest(item)||
           !db.NativePosts(uid).Any(row=>SameReceiptOrMembership(post,row)))throw Changed();
        lock(accepted){
            if(!transfer.Committing||claiming!=null||!ReferenceEquals(parallelSeries,transfer)||
               !accepted.TryAdd(post.Aid,post))throw Changed();
            Volatile.Write(ref parallelSeries,null);
        }
    }
    // An interrupted transfer keeps its complete durable reservation,
    // including any ambiguous add. Only release this exact in-memory lane.
    internal void EndSeries(NativeSeriesTransfer transfer){
        lock(accepted){
            if(!ReferenceEquals(parallelSeries,transfer))return;
            transfer.Cancel();
            Volatile.Write(ref parallelSeries,null);
        }
    }
}
