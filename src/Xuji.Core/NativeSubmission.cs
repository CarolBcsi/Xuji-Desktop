namespace Xuji.Core;

// A single-use, in-process command. Tied to the exact account, directory,
// collection, title, media digest and category shown by the native workspace.
public sealed class NativeSubmission {
    readonly NativeCreator creator;
    readonly NativeIdentity account;
    readonly CreatorDirectory snapshot;
    readonly NativeCategory category;
    readonly CreatorQueueItem item;
    readonly string fingerprint,source;
    readonly bool original;
    int started;
    internal NativeSubmission(NativeCreator creator,NativeIdentity account,CreatorDirectory snapshot,
        NativeCategory category,CreatorQueueItem item,string fingerprint,bool original,string source){
        this.creator=creator;this.account=account;this.snapshot=snapshot;this.category=category;
        this.item=NativePartUpload.Freeze(item);this.fingerprint=fingerprint;this.original=original;this.source=source;
    }
    public Task<NativePost> SubmitAsync(string database,IProgress<NativeProgress> progress,CancellationToken token,byte[]? cover=null){
        token.ThrowIfCancellationRequested();
        if(Interlocked.Exchange(ref started,1)!=0)throw new InvalidOperationException("本条已执行，请查回执，不重复提交。");
        if(!ReferenceEquals(snapshot,creator.Directory)||creator.Account!=account||!creator.Categories.Contains(category))
            throw new InvalidDataException("账号、排片目录或分区已变化，请重新排片。");
        return creator.PublishOne(database,item,account.Uid,category.Tid,original,source,fingerprint,progress,token,cover);
    }
}
public sealed partial class NativeCreator {
    public string? SubmissionBlock(CreatorQueueItem? item,NativeCategory? category,string? hash,bool original,string source)=>
        CheckSubmission(item,category,hash,original,source,null,out _);
    internal string? WorkflowSubmissionBlock(NativeAutoSlot approval,CreatorQueueItem item,NativeCategory? category,
        string? hash,out bool episodeOnly)=>CheckSubmission(item,category,hash,true,"",approval,out episodeOnly);
    string? CheckSubmission(CreatorQueueItem? item,NativeCategory? category,string? hash,bool original,string source,
        NativeAutoSlot? approval,out bool episodeOnly){
        episodeOnly=false;
        if(Account==null)return "等待登录。";
        if(Directory is not {} d)return "等待完整同步。";
        var age=DateTimeOffset.UtcNow-d.Captured;
        if(age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40))return "目录已过期，请同步全部。";
        if(item==null)return "等待排片或核对上一条回执。";
        if(category==null||!Categories.Contains(category))return "请选定可用分区。";
        if(approval!=null&&(!approval.ValidAt(DateTimeOffset.UtcNow)||
            approval.SelectedCategory is {} selected&&category!=selected))return "授权已过期或分区已变化。";
        episodeOnly=true;
        // Historical edits have their own single-use submission path. An
        // existing public video with a traffic notice can be edited there,
        // but it must never qualify for ordinary add or manual submission.
        if(item.HistoricalCandidate is {} history){
            if(approval is not {Continuous:true}||!category.Animation||approval.SelectedCategory!=category||
               history.Target.Uid!=Account.Uid||!approval.Includes(item)||
               history.Inspection is not {Code:"edit_attempt" or "repost_allowed",Cid:>0}||
               item.Revision is not {} review||history.Target.Original.Aid!=review.Aid||
               history.Target.Original.Bvid!=review.Bvid||
               review.Restricted&&(item.Historical==null||history.Target.Traffic==null||
                   history.Inspection.Code!="edit_attempt"||review.Edit?.BeforeCid!=history.Inspection.Cid))
                return "历史补档须由全流程核对原稿、分区和编辑权限。";
        }else if(item.Revision is {CanSubmitRevision:false} prior&&
            (!prior.CanSubmitLinked||item.LinkedGrant is not {Continuous:true} grant||!grant.ValidAt(DateTimeOffset.UtcNow)||
             !grant.Includes(item)||!original))return "原稿仍公开或不允许修订，保留原稿，不重复投稿。";
        if(item.Fresh?.Local?.HeldSplit!=null&&(approval is not {Continuous:true}||!approval.Includes(item)))
            return "停投剧的单集只能由已确认的分 P 方案接续，不能整集另投。";
        if(item.PartOrigins?.Any(p=>p.Fresh?.Local?.HeldSplit!=null)==true&&
           (item.PartOrigins.Length!=1||item.ContinuousReview is not {} single||!single.Grant.OwnsClaim(item)))
            return "单集分 P 与本次选择不一致。";
        if(item.Revision is {Split:not null,RemovedSource:null} split&&approval==null&&
           (item.ContinuousReview is not {} session||!session.Grant.MaySubmitSplit(split)))
            return split.NewSplitSubmission?"先核对原分 P 退回详情和全部视频编号，再提交一个新稿。":
                "首次转分 P 先核验原稿编辑权限，已确认不能编辑才会另投。";
        if(item.Revision is {ReviewedRestart:true} approved&&approval==null&&
           (item.ContinuousReview is not {} flow||!flow.Grant.MaySubmitSplit(approved)))
            return "已审阅的原片先由全流程核对原稿，明确不能编辑时才可另投。";
        if(!item.Enabled||item.Replacement||item.HasReceipt||item.Review||item.Throttled||
            item.Upload!="pending"||item.Render!="done"||item.RetryAt>DateTimeOffset.UtcNow)
            return "此条不符合普通投稿条件，检查名单、补档或回执。";
        if(!long.TryParse(item.Collection,out var id)||!members.TryGetValue(id,out var group)||
            group.OnlySection==null||group.Members==null)return "目标合集不是已核实的单小节，暂不传输。";
        if(!original&&(!Uri.TryCreate(source,UriKind.Absolute,out var link)||link.Scheme!="https"||
            !string.IsNullOrEmpty(link.UserInfo)||source.Length>200))return "转载需填写有效的原始 HTTPS 出处。";
        if(hash is not {Length:64}||!hash.All(char.IsAsciiHexDigit)||item.FreshSha256!=null&&item.FreshSha256!=hash)
            return "等待成片指纹核验；失败时展开下方本地检查。";
        return NativePartUpload.Issue(item,hash);
    }
    public NativeSubmission PrepareSubmission(CreatorQueueItem item,NativeCategory category,string hash,bool original,string source){
        if(item.HistoricalCandidate!=null)throw new InvalidDataException("历史原稿不能通过普通投稿通道发送。");
        if(SubmissionBlock(item,category,hash,original,source) is {} reason)throw new InvalidDataException(reason);
        return new(this,Account!,Directory!,category,item,hash,original,original?"":source);
    }
}

public sealed record NativeReceiptView(string Title,string Stage,string Online,string Collection,int Episode,long Aid,string Bvid,DateTimeOffset Updated,string Message){
    // Set only for an exact pre-submit refusal. A timestamp here is not a retry grant.
    internal DateTimeOffset? PreuploadReviewAt {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? LockDecision {get;init;}
    // Retain the immutable identity for an on-demand, local-only part read.
    // Trial rows have no local receipt. Never expose the media digest on the wire.
    [System.Text.Json.Serialization.JsonIgnore]
    internal NativePost? LocalReceipt{get;init;}
    // Exact local manifest presence is a filter hint only. It says nothing
    // about merge, acceptance, review or whether a transfer can be resumed.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool? HasPartManifest{get;init;}
    // NativePublish persists 提交待核 before sending the add request. A complete local
    // claim in an earlier stage is not an ambiguous reply or evidence of a live transfer.
    // Read-only trial imports omit the media digest. Keep those conservative.
    static string BeforeReceipt(NativePost saved){
        if(saved is not {Aid:0,Bvid:"",Uid:>0,Collection:>0,Episode:>0,Sha256.Length:64}||
           !saved.Sha256.All(char.IsAsciiHexDigit))return "未确认受理";
        return saved.Stage switch{
            "传输中"=>"尚未提交","未提交，待复核"=>"未提交，待复核",_=>"未确认受理"
        };
    }
    public static NativeReceiptView From(NativePost saved,CreatorDirectory? directory)=>new NativeReceiptIndex(directory).View(saved);
    internal static NativeReceiptView Project(NativePost saved,DirectorySeason? season,DirectoryVideo? entry,bool conflict,bool member){
        var state=saved.Aid<=0?BeforeReceipt(saved):conflict?"身份待核":entry==null?"等待回查":entry.State switch{
            0 when NativeReview.TrafficAffected(0,entry.Reason)=>member?
                "公开限流 · 已入集":"公开限流 · 待核入集",
            0 when member=>"已公开 · 已入集",
            0=>"已公开 · 待核入集",-2=>"退回",-4=>"锁定",-50=>"仅自见",-30 or -1=>"审核中",-60=>"转码中",-6=>"处理中",_=>"状态待核"
        };
        return new(saved.Title,saved.Stage,state,season?.Title??"待核对",saved.Episode,saved.Aid,saved.Bvid,
            saved.Updated.ToLocalTime(),entry?.Reason??""){
            LocalReceipt=saved.Uid>0&&saved.Sha256 is {Length:64}&&saved.Sha256.All(char.IsAsciiHexDigit)?saved:null
        };
    }
}
