using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // The normal full quality check hashes this file next. Deny replacement
    // of the approved bytes until this edit or separate submission finishes.
    internal FileStream? PinReviewedInput(NativeReview? row){
        if(row?.Reviewed is not {} proof)return null;
        if(!proof.Binds(row,NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid)??
                throw new InvalidDataException("已审阅原片的投稿回执已变化。"))||
           row.Input?.File!=proof.File||row.Input.Digest!=proof.Hash||
           row.ReviewedRestart&&ReviewedRestartModeCurrent(row)!=true)
            throw new InvalidDataException("已审阅原片的身份或摘要已变化。");
        var pin=File.OpenRead(NativeReviewMedia.SourceFile(proof.File));
        try{CheckMosaicFile(pin);return pin;}
        catch{pin.Dispose();throw;}
    }
    internal bool ReviewedOriginalParts(NativePost post,NativeReview row){
        if(row.Reviewed is not {Accepted:null} proof||!proof.Matches(row)||!proof.Binds(row,post))return false;
        return proof.OldCids==null?PartMembershipManifest(post)==null:
            SeriesManifest(post) is {} parts&&SeriesCids(parts)==proof.OldCids;
    }
}

internal sealed partial class NativeAutoSlot {
    // A denial is scoped to this exact queue selection and original media.
    // Neither a previous run nor a saved preview can grant a separate add.
    sealed record ReviewedDenial(CreatorQueueItem Item,NativeArchiveReadback Detail,string Code,string Permission);
    ReviewedDenial? reviewedDenial;
    internal void BeginReviewedCheck(CreatorQueueItem item){
        if(item.Revision?.ReviewedRestart!=true)return;
        Interlocked.Exchange(ref reviewedDenial,null);
        Interlocked.CompareExchange(ref editUnavailable,null,item);
    }
    internal void RecordReviewedDenial(CreatorQueueItem item,NativeArchiveReadback detail,string code,string permission){
        if(item.Revision is not {Reviewed:{Accepted:null} approval} row||!approval.Matches(row)||
           detail.Uid!=uid||detail.Aid!=row.Aid||detail.Title!=row.Title||detail.Bvid!=row.Bvid||
           !detail.OwnerConfirmed||detail.ReviewPending||!Continuous||!ValidAt(DateTimeOffset.UtcNow))
            throw Changed();
        Interlocked.Exchange(ref reviewedDenial,new(item,detail,code,permission));
    }
    internal bool HasReviewedDenial(CreatorQueueItem item)=>
        Volatile.Read(ref reviewedDenial) is {} proof&&ReferenceEquals(proof.Item,item);
    internal bool ReviewedDenialMatches(NativeReview row,NativeArchiveReadback detail,string? code=null,string? permission=null)=>
        IsEditUnavailable(row)&&Volatile.Read(ref reviewedDenial) is {} refusal&&
        ReferenceEquals(refusal.Item,editUnavailable)&&refusal.Detail==detail&&
        (code==null||refusal.Code==code&&refusal.Permission==permission);
}

public sealed partial class NativeCreator {
    // A multi-P original is never reduced to P1. If the owner API cannot
    // prove that exact archive is uneditable, keep the original untouched.
    async Task ConfirmReviewedDenial(Store db,CreatorQueueItem item,CreatorDirectory directory,
        NativeReview row,Action guard,CancellationToken ct){
        guard();
        if(item.ContinuousReview is not {} run||!run.Grant.IsEditUnavailable(row)||
           db.PreviousForCleanup(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} original||
           !db.ReviewedOriginalParts(original,row)||db.ReviewedRestartModeCurrent(row)!=true||
           directory.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is not {} expected)
            throw new ArchiveRefreshRequiredException(context:"已审阅原片的原稿或权限待核");
        var ids=Store.ReviewedBeforePartCids(row) is {} json?JsonSerializer.Deserialize<long[]>(json):null;
        var data=await ReadForArchiveGuard(()=>Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(original.Bvid),ct));
        guard();
        if(ReadEditTarget(data,original,row,expected,out _,out var code,seriesSource:ids)!=NativeEditOutcome.Unavailable||
           !run.Grant.ReviewedDenialMatches(row,ParseOwnArchive(data,row.Uid,original),code,MediaPermission(data)))
            throw new ArchiveRefreshRequiredException(context:"原稿编辑权限、媒体编号或退回原因已变化，未提交新稿");
    }
}
