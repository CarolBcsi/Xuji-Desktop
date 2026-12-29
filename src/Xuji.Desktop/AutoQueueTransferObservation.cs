using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    // UI-only observations. Two successive attempts can have the same title,
    // file and episode, so only the object issued for this attempt may update it.
    internal enum TransferPhase { Checking,Transmitting,WaitingCommit,Submitting }
    internal sealed class TransferObservation(long user,CreatorQueueItem item,NativeAutoSlot? scope,NativeSeriesTransfer? series,string? digest){
        internal readonly long User=user;
        internal readonly CreatorQueueItem Item=item;
        internal readonly NativeAutoSlot? Scope=scope;
        internal readonly NativeSeriesTransfer? Series=series;
        internal readonly string? Digest=digest;
        internal readonly DateTimeOffset Started=DateTimeOffset.UtcNow;
        internal TransferPhase Phase;
    }
    TransferObservation? primaryObservation,seriesObservation;
    internal void ClearTransferObservations()=>primaryObservation=seriesObservation=null;
    bool Observing(TransferObservation work)=>!closed&&uid==work.User&&ReferenceEquals(work.Scope,Scope)&&
        ReferenceEquals(work,work.Series==null?primaryObservation:seriesObservation);
    bool ObservedTransfer(CreatorQueueItem item){
        bool Same(TransferObservation? work)=>work!=null&&Observing(work)&&
            work.Item.Collection==item.Collection&&work.Item.Episode==item.Episode;
        return Same(primaryObservation)||Same(seriesObservation);
    }
    internal TransferObservation? BeginTransferObservation(long user,CreatorQueueItem item,NativeSeriesTransfer? series=null,string? digest=null){
        if(closed||uid<=0||uid!=user||item.Episode<=0||!long.TryParse(item.Collection,out var collection)||collection<=0)return null;
        if(series==null){
            if(!ReferenceEquals(Current,item))return null;
        }else if(series.Request.Uid!=user||series.Request.Collection!=collection||!ReferenceEquals(series.Request.Item,item)||
            Scope?.IsClaiming(collection,item.Episode)!=true)return null;
        var work=new TransferObservation(user,item,Scope,series,
            series==null?digest??NativePartUpload.ReceiptDigest(item):NativePartUpload.ReceiptDigest(series.Item));
        if(series==null)primaryObservation=work;else seriesObservation=work;
        PublishTransferObservation();
        return work;
    }
    internal void ObserveTransferProgress(TransferObservation? work,NativeProgress progress){
        if(progress.Submitting)AdvanceTransfer(work,TransferPhase.Submitting);
        else if(progress.Total>0&&progress.NewBytes>0)AdvanceTransfer(work,TransferPhase.Transmitting);
    }
    internal void MarkSeriesWaiting(TransferObservation? work){
        if(work?.Series!=null)AdvanceTransfer(work,TransferPhase.WaitingCommit);
    }
    internal void MarkSeriesSubmitting(TransferObservation? work){
        if(work?.Series!=null)AdvanceTransfer(work,TransferPhase.Submitting);
    }
    void AdvanceTransfer(TransferObservation? work,TransferPhase next){
        if(work==null||!Observing(work)||work.Phase>=next)return;
        work.Phase=next;
        PublishTransferObservation();
    }
    internal void EndTransferObservation(TransferObservation? work,NativePost? receipt=null,bool checkMissing=false){
        if(work==null||!ReferenceEquals(work,work.Series==null?primaryObservation:seriesObservation))return;
        bool current=Observing(work);
        if(work.Series==null)primaryObservation=null;else seriesObservation=null;
        if(!current)return;
        if(receipt==null&&checkMissing&&work.Digest is {Length:64}&&
            !workflowPosts.Any(p=>MatchesTransferReceipt(work,p))){
            // A cancelled POST may have crossed the durable pending boundary
            // before its reply was lost. Only look once on the failed path.
            try{
                using var db=new Store(RuntimePaths.Database);
                receipt=db.NativePosts(work.User).SingleOrDefault(p=>MatchesTransferReceipt(work,p));
            }catch(Exception error)when(error is not OutOfMemoryException){
                System.Diagnostics.Trace.TraceError("投稿回执显示核对失败 "+error.GetType().Name);
            }
        }
        if(receipt!=null&&MatchesTransferReceipt(work,receipt))ObserveTransferReceipt(work,receipt);
        PublishTransferObservation();
    }
    static bool MatchesTransferReceipt(TransferObservation work,NativePost receipt)=>
        receipt.Uid==work.User&&receipt.Collection.ToString()==work.Item.Collection&&receipt.Episode==work.Item.Episode&&
        receipt.Title==work.Item.Title&&work.Digest is {Length:64}&&receipt.Sha256==work.Digest&&
        receipt.Updated>=work.Started&&receipt.Updated<=DateTimeOffset.UtcNow&&
        (receipt is {Stage:"已受理",Aid:>0,Bvid.Length:12}&&receipt.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
            receipt.Bvid.All(char.IsAsciiLetterOrDigit)||receipt is {Stage:"提交待核" or "未提交，待复核",Aid:0,Bvid:""});
    // A transfer may finish before the next ranking pass. Keep its
    // exact local receipt visible across release, without changing the ledger.
    void ObserveTransferReceipt(TransferObservation work,NativePost receipt){
        bool Same(NativePost p)=>p.Uid==uid&&p.Collection==receipt.Collection&&p.Episode==receipt.Episode;
        var prior=workflowPosts.Where(Same).Take(2).ToArray();
        // Multiple transitions can share one clock tick. Only a forward
        // transition for this exact transfer may supersede a cached claim.
        // A pre-submit interruption cannot roll back an uncertain POST.
        if(prior.Length>1||prior is [var old]&&(old.Updated>receipt.Updated||old.Updated<work.Started||
            old.Title!=receipt.Title||old.Sha256!=receipt.Sha256||old.Aid!=0||old.Bvid!=""||
            old.Stage!="传输中"&&!(old.Stage=="提交待核"&&receipt.Stage=="已受理")))return;
        workflowPosts=[..workflowPosts.Where(p=>!Same(p)),receipt];
    }
    void PublishTransferObservation(){
        // A display failure must not interrupt a transfer or its final handoff.
        try{PublishWorkflowSnapshot();UpdateQueueEditControls();}
        catch(Exception error)when(error is not OutOfMemoryException){
            System.Diagnostics.Trace.TraceError("投稿进度显示失败 "+error.GetType().Name);
        }
    }
    CreatorQueueWorkflowItem? ProjectTransfer(CreatorQueueWorkflowItem row){
        bool Matches(TransferObservation? work)=>work!=null&&Observing(work)&&
            row.Collection==work.Item.Collection&&row.Episode==work.Item.Episode&&row.Title==work.Item.Title;
        var active=Matches(primaryObservation)?primaryObservation:Matches(seriesObservation)?seriesObservation:null;
        if(active==null||row.HasReceipt&&row.Stage is not ("传输中" or "提交待核" or "accountRecheck"))return null;
        bool parts=active.Series!=null;
        var (state,stage,upload,reason)=active.Phase switch{
            TransferPhase.Transmitting=>(CreatorQueueWorkflowStates.Transmitting,parts?"分 P 传输中":"投稿传输中",
                "transmitting","已开始传输新的媒体数据。"),
            TransferPhase.WaitingCommit=>(CreatorQueueWorkflowStates.Preparing,"分 P 待提交","waitingCommit",
                "各分 P 已传完，等待提交前核对。"),
            TransferPhase.Submitting=>(CreatorQueueWorkflowStates.AwaitingReceipt,parts?"分 P 提交中":"投稿提交中",
                "submitting","正在复核并提交，等待平台答复。"),
            _=>(CreatorQueueWorkflowStates.Preparing,parts?"核对分 P 资料":"核对投稿资料",
                "checking","已领取，等待传输状态。")
        };
        return row with{State=state,Stage=stage,UploadState=upload,BlockingReason=reason,Active=true,
            ExecutionSequence=null,RemovedSequence=null,ControlKey=null,Enabled=false};
    }
}
