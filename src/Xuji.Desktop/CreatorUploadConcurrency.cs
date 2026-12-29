using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // All three admissions run on the same dispatcher. Never await another
    // transfer here: a staged revision or series needs this dispatcher to
    // release the final commit turn before it can leave the lane.
    internal readonly record struct UploadOccupancy(bool Ordinary,bool Multipart,bool Reserved){
        internal bool Blocks(bool incomingMultipart,bool exclusive,bool splitLeads=false)=>
            Reserved||exclusive&&(Multipart||Ordinary&&(incomingMultipart||splitLeads));
    }
    bool foregroundMultipart,foregroundExclusive,trafficInspecting;
    // Disarm revokes the grant synchronously. The actual HTTP tasks may
    // still be unwinding until their finally blocks release both owners.
    string? ManualTransferBlock=>slot==null&&(parallelEdit!=null||parallelSeries!=null)?
        "上一轮传输正在收尾，结束后可手动投稿。":null;
    void RefreshAfterTransferExit(){
        if(!closed&&slot==null&&running==null&&ManualTransferBlock==null)Controls();
    }
    UploadOccupancy UploadsInFlight=>new(
        trafficInspecting||parallelEdit!=null||queue.HasUploadClaim&&!foregroundMultipart,
        parallelSeries!=null||queue.HasUploadClaim&&foregroundMultipart,
        parallelSeries?.Exclusive==true||queue.HasUploadClaim&&foregroundExclusive);

    bool AllowSeriesStart(Store db,long uid,CreatorQueueItem row,out bool exclusive){
        exclusive=queue.ReadMultipartMode(db,uid);
        return !UploadsInFlight.Blocks(true,exclusive)&&(!exclusive||queue.SplitMayLead(row));
    }
    bool AllowOrdinaryEdit(Store db,long uid){
        bool exclusive=queue.ReadMultipartMode(db,uid);
        return !UploadsInFlight.Blocks(false,exclusive)&&!(exclusive&&queue.SplitHasTurn);
    }
    bool WaitForTransferSlot(bool multipart,bool exclusive){
        var active=UploadsInFlight;
        if(!active.Blocks(multipart,exclusive,exclusive&&active.Ordinary&&!multipart&&queue.SplitHasTurn))return false;
        autoState="waiting";
        var next=DateTimeOffset.UtcNow.AddSeconds(15);
        if(nextAfterReceipt==null||nextAfterReceipt>next)nextAfterReceipt=next;
        status.Text=automaticHint.Text=flowHint.Text=active.Multipart&&!active.Ordinary?
            "分 P 独占上传中，整集结束后接续排片。"+ParallelSeriesLabel:
            "分 P 将独占上传，先等已领取的稿件结束。"+ParallelEditLabel;
        return true;
    }
}

public sealed partial class AutoQueuePanel {
    internal bool HasUploadClaim=>claimedItem!=null;
    internal bool SplitHasTurn=>ReadySeries is {} ready&&SplitMayLead(ready.Item);
    internal bool IsMultipartCandidate(CreatorQueueItem item)=>SeriesRequest(item)!=null||
        item.Parts is {Length:>1}||item.Fresh?.Local?.HeldSplit!=null||item.Revision?.Split!=null;

    // The ordinary lane normally skips ready series jobs because they can
    // upload in parallel. Under exclusivity use the original ranked list,
    // including user positions and the verified resume turn.
    internal bool SplitMayLead(CreatorQueueItem split){
        if(ranking!=null)return false;
        if(Current is not {} current)return true;
        if(current.Collection==split.Collection&&current.Episode==split.Episode)return true;
        if(workflowPick is not {} pick)return false;
        foreach(var item in pick.Choices){
            if(item.Collection==current.Collection&&item.Episode==current.Episode)return false;
            if(item.Collection==split.Collection&&item.Episode==split.Episode)return true;
        }
        return false;
    }
}
