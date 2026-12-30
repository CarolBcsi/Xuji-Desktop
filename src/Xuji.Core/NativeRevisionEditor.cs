using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Authoring service for the existing logged-in account. Do not copy the
    // archive wholesale: it also contains server-side moderation/owner fields.
    // Protocol reference: https://github.com/biliup/biliup/blob/master/crates/biliup/src/uploader/bilibili.rs
    const string EditRoute="/x/vu/web/edit";
    static readonly string[] PreservedEditFields=[
        "aid","title","cover","cover43","copyright","source","tid","tid_v2","human_type2","tag",
        "desc_format_id","desc","desc_v2","dynamic","no_reprint","is_only_self","subtitle","recreate",
        "interactive","act_reserve_create","no_disturbance","mission_id","dolby","lossless_music",
        "up_selection_reply","up_close_reply","up_close_danmu","charging_pay","is_360","is_ugc_pay",
        "season_id","section_id","topic_id","topic_name","topic_detail","open_subtitle"
    ];

    static bool EditProhibited(string reason)=>NativeReview.SubmissionForbidden(reason)||new[]{"投诉","侵权","著作权","版权","未授权","未经授权",
        "禁止投稿","禁止上传","禁止重投","不得重投","不可重投","暂不可投稿","禁止发布","禁投","封禁",
        "账号受限","身份核实","验证","风控","风险控制","安全检查","权限不足","登录失效","违规","申诉"}
        .Any(reason.Contains);

    internal static bool EquivalentArchiveReason(int state,string first,string second){
        if(first==second)return true;
        if(state is not (-4 or -2))return false;
        // Only normalize punctuation and the platform's generic placeholder.
        // A newly specific reason always requires a new decision.
        static string Normalize(string text){
            var parts=text.Split(" · ",2,StringSplitOptions.TrimEntries);
            var status=parts[0].TrimEnd('。','.');
            if(parts.Length==1||parts[1].TrimEnd('。','.') is "" or "稿件中发现问题")return status;
            return status+" · "+parts[1].TrimEnd('。','.');
        }
        return Normalize(first).Length>0&&Normalize(first)==Normalize(second);
    }

    static bool ExplicitEditRefusal(string reason)=>reason.Trim().TrimEnd('。','！','!') is
        "稿件不可编辑" or "该稿件不可编辑" or "该稿件不允许编辑" or "该稿件不支持编辑" or
        "稿件已锁定，无法编辑" or "稿件已锁定，不可编辑" or "该稿件无法编辑" or "稿件无法编辑" or
        "该稿件不允许修改" or "该稿件不支持换源" or "该稿件不可修改" or "不支持更换视频源";

    // Only a pinned series round can edit multiple existing parts. Match the
    // entire ordered CID list, including each part's owner and page metadata.
    static bool SeriesSourceMatches(JsonElement data,NativeArchiveReadback detail,long[] prior){
        if(prior.Length<2||detail.Parts!=prior.Length||detail.Cid!=null||
           detail.PartCids!=JsonSerializer.Serialize(prior)||!detail.OwnerConfirmed||
           detail.State is not (-2 or -4)||detail.Copyright is not (1 or 2)||
           AmbiguousField(data,"can_edit")||AmbiguousField(data,"reject_reason"))return false;
        var arc=Field(data,"archive");
        if(new[]{"state_desc","reason","reject_reason","audit","is_edit","can_edit"}
            .Any(key=>AmbiguousField(arc,key))||AmbiguousField(Field(arc,"audit"),"reason")||
            AmbiguousField(Field(arc,"audit"),"reject_reason"))return false;
        return Field(data,"videos").EnumerateArray().All(part=>
            !new[]{"title","filename","desc"}.Any(key=>AmbiguousField(part,key)));
    }
    static bool SameSeriesPermissions(JsonElement before,JsonElement after){
        static string Flag(JsonElement obj,string key)=>Field(obj,key) is {ValueKind:not JsonValueKind.Undefined} value?
            value.GetRawText():"";
        var a=Field(before,"archive");
        var b=Field(after,"archive");
        return ArchiveReason(S(a,"state_desc"),ArchiveExplanation(a,before))==
               ArchiveReason(S(b,"state_desc"),ArchiveExplanation(b,after))&&
            Flag(a,"can_edit")==Flag(b,"can_edit")&&Flag(a,"is_edit")==Flag(b,"is_edit")&&
            Flag(before,"can_edit")==Flag(after,"can_edit")&&MediaPermission(before)==MediaPermission(after);
    }
    // A null decision means the exact existing media is eligible for an
    // edit attempt. Missing edit flags do NOT prove that editing is denied.
    NativeEditOutcome? ReadEditTarget(JsonElement data,NativePost post,NativeReview review,
        DirectoryVideo expected,out JsonObject body,out string reasonCode,HistoricalReturnProof? historyDetail=null,
        long[]? seriesSource=null){
        body=new();
        reasonCode="owner_unverified";
        const NativeEditOutcome hold=NativeEditOutcome.NeedsAttention;
        var arc=Field(data,"archive");
        if(N(arc,"mid")!=post.Uid)return hold;
        NativeArchiveReadback detail;
        reasonCode="receipt_mismatch";
        try{detail=ParseOwnArchive(data,post.Uid,post);}
        catch(InvalidDataException){return hold;}
        var reason=ArchiveReason(detail.Status,detail.Explanation);
        // The directory's generic status can schedule this owner read, but
        // both reads must independently confirm the held decision and state.
        bool corrected=seriesSource!=null&&review.ManualSource is {} manual&&manual.Matches(review)&&
            detail.State==manual.HeldState&&review.SameHeldReturn(expected.State,expected.Reason)&&
            (review.BeforeRestart is {HeldSeriesSource:true} held?held.MatchesSourceDetail(detail.State,reason):
                detail.State==-2&&reason==review.Reason);
        if(review.Reviewed is {Accepted:null} approved){
            corrected=approved.Matches(review)&&approved.Binds(review,post)&&approved.State==detail.State&&
                review.SameHeldReturn(expected.State,expected.Reason)&&review.BeforeRestart is {} prior&&
                prior.MatchesSourceDetail(detail.State,reason)&&
                (approved.OldCids==null?seriesSource==null:
                    seriesSource!=null&&approved.OldCids==JsonSerializer.Serialize(seriesSource));
            if(!corrected){reasonCode="reason_changed";return hold;}
        }
        reasonCode=InconclusiveRightsNotice(detail)?"reason_changed":
            NativeReview.RightsComplaint(reason)?"rights_complaint":
            NativeReview.SexualReason(reason,review.HadPublicReceipt)&&!corrected?"sexual_hold":
            review.ManualSource!=null&&!corrected?"reason_changed":
            detail.State is -2 or -4&&(reason.Contains("版权")||reason.Contains("侵权")&&reason.Contains("权利人"))?"copyright_restricted":
            EditProhibited(reason)?"publication_restricted":
            detail.State!=expected.State||detail.State is not (0 or -2 or -4)?"state_changed":
            detail.Status.Length==0?"status_missing":
            seriesSource!=null&&!SeriesSourceMatches(data,detail,seriesSource)?"part_changed":
            seriesSource==null&&detail.Parts!=1?"not_single_part":
            !detail.OwnerConfirmed?"part_or_collection_mismatch":
            seriesSource==null&&detail.Cid is not >0?"cid_missing":
            detail.Category is not >0?"category_missing":
            MediaEditHold(data,seriesSource==null&&!review.ReviewedRestart) is {Length:>0} mediaHold?mediaHold:
            seriesSource!=null&&MediaPermission(data)=="missing"?"replace_unverified":
            detail.Copyright is not (1 or 2 or 3)?ArchiveTypeReason(arc):
            detail.Copyright==3&&MediaPermission(data)!="allowed"?"copyright_type_3":
            detail.Copyright==3&&(detail.WebOrigin==null||WebSwitch(Field(arc,"had_passed"))==false)?"creation_statement_invalid":
            DirectoryCopyright(detail) is int stored&&stored!=detail.Copyright?"copyright_changed":
            detail.ReviewPending?"under_review":
            review.WebOrigin is {} pinned&&!pinned.Matches(detail)?"copyright_changed":
            detail.State==0&&(!NativeTrafficEdit.Allowed(expected)||!detail.Affected&&!detail.Normal)?"traffic_changed":
            historyDetail!=null&&ReadHistoricalReturn(data,post,review,expected,detail)!=historyDetail?"reason_changed":
            historyDetail==null&&detail.State!=0&&!corrected&&!EquivalentArchiveReason(detail.State,reason,expected.Reason)?"reason_changed":
            review.Edit is {} reservation&&(detail.Cid!=reservation.BeforeCid||
                detail.Duration!=reservation.OriginalSeconds)?"part_changed":"";
        if(reasonCode!="")return hold;
        reasonCode="part_or_collection_mismatch";
        var part=Field(data,"videos")[0];
        if(N(part,"aid") is >0 and long ownerAid&&ownerAid!=post.Aid||
           N(arc,"season_id") is >0 and long parent&&parent!=post.Collection||
           N(arc,"dtime")>DateTimeOffset.UtcNow.ToUnixTimeSeconds())return hold;

        reasonCode="edit_flags_inconsistent";
        bool? permission=null;
        foreach(var flag in new[]{Field(arc,"can_edit"),Field(arc,"is_edit"),Field(data,"can_edit")}){
            if(flag.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            bool? allowed=flag.ValueKind switch{
                JsonValueKind.True=>true,JsonValueKind.False=>false,
                JsonValueKind.Number when flag.TryGetInt32(out int value)&&value is 0 or 1=>value==1,
                _=>null
            };
            if(allowed==null||permission.HasValue&&permission!=allowed)return hold;
            permission=allowed;
        }
        if((seriesSource!=null||review.ReviewedRestart)&&MediaPermission(data)=="disabled"){
            reasonCode="replace_disabled";
            return detail.Copyright==3?hold:NativeEditOutcome.Unavailable;
        }
        reasonCode=permission==false?"edit_disabled":ExplicitEditRefusal(detail.Explanation)?"edit_denied":"locked";
        if(permission==false||ExplicitEditRefusal(detail.Explanation))
            return detail.Copyright==3?hold:NativeEditOutcome.Unavailable;
        // A lock without an explicit editing decision cannot authorize a new AID.
        if(permission==null&&(detail.State==-4||review.ManualSource!=null||review.ReviewedRestart))return hold;
        reasonCode="metadata_incomplete";
        if(string.IsNullOrWhiteSpace(S(arc,"tag"))||string.IsNullOrWhiteSpace(S(arc,"cover"))||
           Field(arc,"desc").ValueKind!=JsonValueKind.String||
           ArchiveSource(arc) is "invalid" or "ambiguous"||
           detail.Copyright==2&&string.IsNullOrWhiteSpace(S(arc,"source"))||
           N(arc,"is_only_self") is not (null or 0 or 1))return hold;

        foreach(var key in PreservedEditFields){
            var value=Field(arc,key);
            if(value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                body[key]=JsonNode.Parse(value.GetRawText());
        }
        if(!PreserveWebSettings(data,body,detail.Copyright,out reasonCode))return hold;
        // Owner detail wraps these two IDs with display metadata. web/edit
        // accepts the numeric values only. Never guess a missing value.
        foreach(var (key,member) in new[]{("human_type2","id"),("recreate","switch")}){
            var raw=Field(arc,key);
            if(raw.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            var scalar=raw.ValueKind==JsonValueKind.Object?Field(raw,member):raw;
            reasonCode=key+"_invalid";
            if(scalar.ValueKind!=JsonValueKind.Number||!scalar.TryGetInt32(out var number)||
               (key=="recreate"?number is < -1 or >1:number<0))return hold;
            body[key]=number;
        }
        // archive/view may use type_id for rich text, while web/edit expects
        // type. Keep the entire node, including any mention's text and biz_id.
        if(body["desc_v2"] is {} rich){
            reasonCode="rich_description_invalid";
            if(rich is not JsonArray nodes)return hold;
            foreach(var node in nodes){
                if(node is not JsonObject partNode)return hold;
                if(partNode.TryGetPropertyValue("type_id",out var kind)){
                    if(partNode.TryGetPropertyValue("type",out var current)&&!JsonNode.DeepEquals(current,kind))return hold;
                    partNode.Remove("type_id");
                    partNode["type"]=kind;
                }
                if(partNode["type"] is not JsonValue type||!type.TryGetValue<int>(out var number)||number<1)return hold;
            }
        }
        reasonCode=permission==true||MediaPermission(data)=="allowed"?"edit_allowed":"edit_attempt";
        body["web_os"]=1;
        var videos=new JsonArray();
        foreach(var video in Field(data,"videos").EnumerateArray())videos.Add(new JsonObject{
            ["title"]=S(video,"title") is {Length:>0} partTitle?partTitle:post.Title,
            ["desc"]=S(video,"desc"),["cid"]=N(video,"cid")!.Value,["filename"]=S(video,"filename")
        });
        body["videos"]=videos;
        return null;
    }

    internal sealed record EditInspection(string Decision,string ReasonCode,int? State,bool OwnerConfirmed,
        bool SinglePart,bool HasCid,bool HasCategory,bool HasCopyright,bool HasEditFlag,bool HasStatus,
        bool HasTag,bool HasCover,bool HasDescription,bool ReasonMatches,long? Cid){
        public string[] ReasonTags {get;init;}=[];
        public string? ReasonDetail{get;init;}
        public int? PartCount{get;init;}
        public bool? PartOrderConfirmed{get;init;}
        public string? ReturnCategory{get;init;}
        internal HistoricalReturnProof? ReturnProof{get;init;}
        public string[] EditFields {get;init;}=[];
        public bool RequiresTypeConversion {get;init;}
        public bool RequiresRecreateConversion {get;init;}
        public bool RequiresRichTextConversion {get;init;}
        public bool PendingReview {get;init;}
        public bool? OriginalCopyright {get;init;}
        public bool? HasDuration {get;init;}
        public bool? OwnerLinkMatches {get;init;}
        public bool? TrafficAffected {get;init;}
        public bool? PublicNormal {get;init;}
        public ArchiveRightsInspection? Rights {get;init;}
        internal NativeWebOrigin? ConfirmedWebOrigin {get;init;}
        // Valid only for an owner-confirmed original historical work with
        // an explicit editing refusal and a separately verified reason.
        internal int? RepostCategory {get;init;}
        internal int? ConfirmedEditCategory {get;init;}
        internal long? ConfirmedTrafficSeconds {get;init;}
    }
    internal async Task<EditInspection> InspectOriginalAsync(NativePost post,NativeReview review,CancellationToken ct){
        if(Account is not {} user||post.Uid!=user.Uid||post.Uid!=review.Uid||post.Aid<=0||post.Aid!=review.Aid||
           post.Title!=review.Title||post.Bvid!=review.Bvid||post.Episode!=review.Episode||post.Collection!=review.Collection||
           post.Bvid.Length!=12||!post.Bvid.StartsWith("BV",StringComparison.Ordinal)||!post.Bvid.All(char.IsAsciiLetterOrDigit)||
           Directory is not {} directory||directory.Videos.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).Take(2).ToArray() is not [var expected]||
           expected.Title!=post.Title||expected.Aid!=post.Aid||expected.Bvid!=post.Bvid)
            throw new InvalidDataException("没有唯一匹配的原稿。");
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid),ct);
        ct.ThrowIfCancellationRequested();
        if(Account!=user||!ReferenceEquals(Directory,directory))throw new InvalidDataException("账号或目录已更新。");
        return InspectOwnerResponse(data,user,post,review,expected);
    }
    EditInspection InspectOwnerResponse(JsonElement data,NativeIdentity user,NativePost post,NativeReview review,DirectoryVideo expected){
        var arc=Field(data,"archive");
        var detail=ParseOwnArchive(data,user.Uid,post);
        var historyDetail=ReadHistoricalReturn(data,post,review,expected,detail);
        var decision=ReadEditTarget(data,post,review,expected,out var body,out var code,historyDetail);
        string[] terms=["版权","申诉","违规","验证","风控","禁投","禁止","封禁","侵权","投诉","权利人","色情","露点",
            "未授权","著作权","允许修改","修改后","重新投稿","锁定","无法编辑","清晰度","不适宜","受限",
            "版权问题","版权方","版权类型","版权声明","版权内容","版权原因","涉嫌版权","版权限制","版权保护",
            "版权争议","版权受限","相关授权","获得授权","未经授权","提供授权","上传授权","请修改","请删除",
            "不得重投","禁止投稿","不予通过","重复投稿","自行修改","重新提交","申诉通过","已解除"];
        string explanation=ArchiveReason(detail.Status,detail.Explanation);
        var richNodes=Field(arc,"desc_v2");
        bool web=detail.Copyright==3&&detail.WebOrigin!=null&&code=="edit_allowed"&&decision==null;
        bool editable=post.Stage=="历史目录核对"&&post.Sha256==""&&review.HadPublicReceipt&&
            detail.OwnerConfirmed&&(detail.Copyright==1||web)&&detail.Category>0&&detail.Parts==1&&
            !detail.ReviewPending&&detail.Cid>0&&decision==null&&code is "edit_attempt" or "edit_allowed";
        return new(decision?.ToString()??"EligibleForAttempt",code,detail.State,N(arc,"mid")==user.Uid,
            detail.Parts==1,detail.Cid>0,detail.Category>0,detail.Copyright is 1 or 2||web,
            MediaPermission(data)!="missing"||new[]{Field(arc,"can_edit"),Field(arc,"is_edit"),Field(data,"can_edit")}
                .Any(x=>x.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)),
            detail.Status.Length>0,S(arc,"tag").Length>0,S(arc,"cover").Length>0,
            Field(arc,"desc").ValueKind==JsonValueKind.String,EquivalentArchiveReason(detail.State,explanation,expected.Reason),detail.Cid){
                ReasonTags=terms.Where(explanation.Contains).ToArray(),
                PartCount=detail.OwnerConfirmed?detail.Parts:null,
                PartOrderConfirmed=detail.OwnerConfirmed&&review.SeriesRound is {} round?
                    detail.PartCids!=null&&detail.PartCids==round.Cids:null,
                ReturnCategory=detail.State is not (-2 or -4)||!detail.OwnerConfirmed?null:
                    detail.ReviewPending?"pending":NativeReview.RightsComplaint(explanation)?"rights_complaint":
                    NativeReview.SexualReason(explanation,review.HadPublicReceipt)?"content_hold":
                    NativeReview.SubmissionForbidden(explanation)?"publication_restricted":
                    Store.ExplicitCopyrightReturn(detail.State,explanation)?"copyright_return":
                    explanation.Contains("版权")?"copyright_check":null,
                ReturnProof=editable?historyDetail:null,
                ReasonDetail=editable&&historyDetail!=null?HistoricalReturnProof.Summary:
                    code=="reason_changed"&&HistoricalReturnProof.Generic(expected)&&explanation.Contains("露点")?
                        HistoricalReturnProof.Unclear:null,
                EditFields=body.Select(k=>k.Key+"="+k.Value?.GetValueKind().ToString()).ToArray(),
                RequiresTypeConversion=Field(arc,"human_type2").ValueKind==JsonValueKind.Object,
                RequiresRecreateConversion=Field(arc,"recreate").ValueKind==JsonValueKind.Object,
                RequiresRichTextConversion=richNodes.ValueKind==JsonValueKind.Array&&
                    richNodes.EnumerateArray().Any(n=>Field(n,"type_id").ValueKind!=JsonValueKind.Undefined),
                PendingReview=detail.ReviewPending,
                OriginalCopyright=detail.Copyright is 1 or 2?detail.Copyright==1:null,
                HasDuration=detail.Duration is >0 and <=86400,
                OwnerLinkMatches=detail.OwnerConfirmed,
                TrafficAffected=detail.State==0?detail.Affected:null,
                PublicNormal=detail.State==0?detail.Normal:null,
                Rights=detail.OwnerConfirmed?DescribeRights(data,detail,user):null,
                ConfirmedWebOrigin=editable&&web?detail.WebOrigin:null,
                ConfirmedEditCategory=editable?detail.Category:null,
                ConfirmedTrafficSeconds=editable&&review.Restricted&&detail.State==0&&NativeTrafficEdit.Allowed(expected)&&
                    (detail.Affected||detail.Normal)&&detail.Duration>0?detail.Duration:null,
                RepostCategory=post.Stage=="历史目录核对"&&post.Sha256==""&&review.HadPublicReceipt&&
                    detail.OwnerConfirmed&&detail.Copyright==1&&detail.Category>0&&detail.Parts==1&&
                    !detail.ReviewPending&&detail.Cid>0&&decision==NativeEditOutcome.Unavailable&&
                    code is "edit_disabled" or "edit_denied"&&NativeRepairPlan.HistoricalRepostReason(expected)&&
                    explanation==expected.Reason?detail.Category:null
            };
    }

    // Web edits can acknowledge with code 0 alone. An acknowledgement never
    // confirms replacement: only the subsequent read of this AID's new CID can.
    static bool EditAcknowledged(JsonElement reply,JsonElement receipt,NativePost post,long cid,out bool hasIds,
        long[]? seriesTargets=null){
        hasIds=false;
        if(receipt.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))return false;
        foreach(var row in new[]{reply,receipt}){
            if(row.ValueKind!=JsonValueKind.Object)continue;
            if(seriesTargets!=null){
                if(new[]{"mid","aid","bvid","cid","cids","videos"}.Any(key=>AmbiguousField(row,key)))return false;
                foreach(var key in new[]{"cids","videos"}){
                    var values=Field(row,key);
                    if(values.ValueKind==JsonValueKind.Undefined)continue;
                    if(values.ValueKind!=JsonValueKind.Array||values.GetArrayLength()!=seriesTargets.Length)return false;
                    int index=0;
                    foreach(var value in values.EnumerateArray()){
                        long expected=seriesTargets[index++];
                        if(key=="cids"){
                            if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out var id)||id!=expected)return false;
                        }else if(AmbiguousField(value,"cid")||N(value,"cid")!=expected||
                            Field(value,"aid").ValueKind!=JsonValueKind.Undefined&&N(value,"aid")!=post.Aid||
                            Field(value,"mid").ValueKind!=JsonValueKind.Undefined&&N(value,"mid")!=post.Uid||
                            Field(value,"bvid").ValueKind!=JsonValueKind.Undefined&&S(value,"bvid")!=post.Bvid)return false;
                    }
                }
            }
            foreach(var property in row.EnumerateObject()){
                switch(property.Name.ToLowerInvariant()){
                    case "aid":
                        if(property.Name!="aid"||N(row,"aid")!=post.Aid)return false;
                        hasIds=true;
                        break;
                    case "bvid":
                        if(property.Name!="bvid"||S(row,"bvid")!=post.Bvid)return false;
                        hasIds=true;
                        break;
                    case "mid":
                        if(property.Name!="mid"||N(row,"mid")!=post.Uid)return false;
                        break;
                    case "cid":
                        if(property.Name!="cid"||N(row,"cid")!=cid)return false;
                        break;
                }
            }
        }
        return true;
    }

    // The caller owns a durable, exclusive reservation and the publication
    // quality checks. Return the new media id even for a lost edit reply, so
    // the original archive can be reconciled without sending a second edit.
    internal static bool SameTrafficTarget(NativeReview row,CreatorDirectory before,CreatorDirectory? after,DateTimeOffset now){
        if(after==null||after.Captured<before.Captured||row.Edit?.Phase!=NativeTrafficEdit.Editing||
           row.PendingEdit!=null||!NativeRepairPlan.Complete(after)||!Store.TrafficDirectoryMatches(row,after,now))return false;
        var previous=before.Seasons.FirstOrDefault(s=>s.Id==row.Collection);
        var current=after.Seasons.Single(s=>s.Id==row.Collection);
        return previous is {Complete:true,State:0}&&previous.Title==current.Title&&
            previous.Members.Contains(row.Aid)&&before.Videos.SingleOrDefault(v=>v.Aid==row.Aid)==
                after.Videos.Single(v=>v.Aid==row.Aid);
    }

    // The durable callback gets the entire ordered CID set, never just P1.
    // A split replacement edits one episode in place, with no remove request.
    internal sealed record SplitEdit(Store Db,CreatorQueueItem Item,Action<long[],long> Register){
        internal Action<long[],long[]>? RegisterSeries{get;init;}
        internal bool Matches(NativePost post,NativeReview row){
            if(row is not {Action:NativeReview.ReplacedAction,Split:not null,CanSubmitRevision:true,
                    PartList:not null,RemovedSource:null}||row.SeriesRound==null&&row.BeforeRestart==null||
               row.RestartAid!=post.Aid||row.Reason==NativeReview.ConfirmedRemoval||
               Item.Revision!=row||Item.Episode!=post.Episode||Item.Collection!=post.Collection.ToString()||
               row.Title!=post.Title||Item.Title!=row.SubmittedTitle||Item.PartOrigins!=null||Item.Parts is not {Length:>0} parts||
               NativePartUpload.Issue(Item,row.Digest)!=null)return false;
            if(row.SeriesRound!=null&&(RegisterSeries==null||row.SingleSplit!=null||row.Edit!=null||row.WebOrigin!=null||
               !Db.AuthorizedSeriesRevision(row)||Db.PriorSeriesParts(post,row) is not {Length:>1} prior||
               prior.Length!=parts.Length||row.ManualSource==null&&
                   parts.Where((p,i)=>p.Start!=prior[i].Start||p.Duration!=prior[i].Duration).Any()))return false;
            return parts.SequenceEqual(Store.ReviewParts(row)??[]);
        }
    }
    // Replacing an existing P and adding another P have separate permissions.
    // An omitted add flag on a legacy response is not an explicit refusal.
    internal static string ExtraPartPermission(JsonElement data,int requested){
        var previous=Field(data,"videos");
        if(requested<=0||previous.ValueKind!=JsonValueKind.Array||previous.GetArrayLength()==0)return "invalid";
        if(requested<=previous.GetArrayLength())return "not_required";
        var check=Field(data,"replace_check");
        if(AmbiguousField(data,"replace_check")||AmbiguousField(check,"can_add_video"))return "invalid";
        var flag=Field(check,"can_add_video");
        if(flag.ValueKind==JsonValueKind.Undefined)return "missing";
        return WebSwitch(flag) switch{true=>"allowed",false=>"disabled",_=>"invalid"};
    }
    internal async Task<(NativeEditOutcome Outcome,long NewCid)> EditOriginalAsync(
        NativePost post,NativeReview review,Action guard,IProgress<NativeProgress> progress,CancellationToken ct,
        Action<long,long>? beforeSubmit=null,Action<string>? observe=null,Func<CancellationToken,Task>? waitForCommit=null,
        long? historicalCid=null,int? historicalCategory=null,NativeWebOrigin? historicalOrigin=null,string? historicalCaption=null,
        HistoricalReturnProof? historicalReturn=null,Action<EditInspection>? renewHistorical=null,SplitEdit? splitEdit=null,
        Func<CancellationToken,Task>? checkSeries=null,Store? preuploadStore=null,
        Action<NativeArchiveReadback,string,string>? reviewedDenial=null){
        ct.ThrowIfCancellationRequested();
        const NativeEditOutcome hold=NativeEditOutcome.NeedsAttention;
        if(historicalReturn!=null&&(historicalCid!=historicalReturn.Cid||historicalOrigin==null||review.Action!=NativeReview.Repair)||
           historicalCid==null&&(historicalCaption!=null||historicalOrigin!=null)||
           historicalCaption is not (null or "简中" or "繁中" or "简繁"))return (hold,0);
        long[]? seriesSource=null;
        if(review.SeriesRound!=null&&splitEdit==null)return (hold,0);
        if(splitEdit!=null)preuploadStore=splitEdit.Db;
        if(review.Reviewed is {Accepted:null} approvalSource){
            if(!approvalSource.Matches(review)||!approvalSource.Binds(review,post)||
                beforeSubmit==null&&splitEdit==null||historicalCid!=null||waitForCommit!=null||
                preuploadStore!=null&&!preuploadStore.ReviewedOriginalParts(post,review))return (hold,0);
            if(approvalSource.OldCids is {} ids){
                if(preuploadStore==null||JsonSerializer.Deserialize<long[]>(ids) is not {Length:>1} previous)
                    return (hold,0);
                seriesSource=previous;
            }
        }
        if(splitEdit!=null){
            if(beforeSubmit!=null||waitForCommit!=null||historicalCid!=null||historicalReturn!=null||
               historicalCategory!=null||renewHistorical!=null)return (hold,0);
            splitEdit=splitEdit with{Item=NativePartUpload.Freeze(splitEdit.Item)};
            if(!splitEdit.Matches(post,review))return (hold,0);
            if(review.SeriesRound!=null){
                if(splitEdit.Db.PriorSeriesParts(post,review) is not {Length:>1} old||
                   old.Length!=splitEdit.Item.Parts!.Length)return (hold,0);
                seriesSource=old.Select(p=>p.UploadedCid).ToArray();
            }
        }
        var submittedTitle=historicalCaption==null?review.SubmittedTitle:CreatorFreshProof.FormatTitle(post.Title,historicalCaption);
        if(submittedTitle.Length>80||submittedTitle.Any(char.IsControl))return (hold,0);
        var retained=historicalOrigin??review.WebOrigin;
        if(Account is not {} user||user.Uid<=0||post.Uid!=user.Uid||review.Uid!=user.Uid||
           (historicalCid==null?post.Sha256 is not {Length:64}||!post.Sha256.All(char.IsAsciiHexDigit):
                post.Sha256!=""||post.Stage!="历史目录核对"||historicalCategory is not >0)||
           post.Aid<=0||post.Bvid.Length!=12||!post.Bvid.StartsWith("BV",StringComparison.Ordinal)||
           !post.Bvid.All(char.IsAsciiLetterOrDigit)||review.Aid!=post.Aid||review.Bvid!=post.Bvid||
           review.Collection!=post.Collection||review.Episode!=post.Episode||review.Title!=post.Title||
           review.PendingEdit!=null||splitEdit==null&&(review.Split!=null||review.PartList!=null||
               !review.ReviewedRestart&&review.Action is not (NativeReview.First or NativeReview.Second or NativeReview.Repair))||
           review.Edit is {} edit&&(edit.Phase!=NativeTrafficEdit.Editing||!edit.Matches(review)||edit.FirstDigest!=review.Digest)||
           review.Output.Length==0||review.Digest.Length!=64||review.Input?.Digest is not {Length:64}||
           Directory is not {} directory||directory.Videos.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).Take(2).ToArray()
               is not [var expected]||expected.Aid!=post.Aid||expected.Bvid!=post.Bvid||expected.Title!=post.Title||
           EditProhibited(review.Reason)||
           (review.ReviewedRestart?!review.SameHeldReturn(expected.State,expected.Reason):review.ManualSource is {} approval?
                seriesSource==null||!approval.Matches(review)||!review.SameHeldReturn(expected.State,expected.Reason):
                expected.Reason!=review.Reason||NativeReview.SexualReason(review.Reason,review.HadPublicReceipt))||
           submittedTitle!=post.Title&&directory.Videos.Any(v=>v.Title==submittedTitle))
            return (hold,0);

        // A transfer cannot confer a posting grant or refresh the account
        // directory. Only an already checked, durably tracked original may
        // finish uploading across the age boundary. Its final check is below.
        bool transferring=false;
        DateTimeOffset? targetChecked=null;
        bool renewable=historicalCid==null&&(beforeSubmit!=null||splitEdit!=null)&&NativeRepairPlan.Complete(directory);
        void Check()=>CheckPhase(false);
        void CheckTransfer()=>CheckPhase(true);
        void CheckPhase(bool binary){
            ct.ThrowIfCancellationRequested();
            guard();
            NativePreuploadGate.Check(preuploadStore,post.Uid);
            var current=Directory;
            if(binary&&waitForCommit!=null&&current==null&&RefreshingDirectory&&ReferenceEquals(Account,user)){
                var observedAge=DateTimeOffset.UtcNow-directory.Captured;
                if(observedAge>=TimeSpan.Zero&&(observedAge<=TimeSpan.FromMinutes(40)||transferring&&renewable))return;
            }
            // Only a separately staged traffic edit may span *other* posts'
            // directory refreshes. Its exact owner and member must be unchanged.
            if(!ReferenceEquals(current,directory)&&waitForCommit!=null&&
               SameTrafficTarget(review,directory,current,DateTimeOffset.UtcNow))
                directory=current!;
            var now=DateTimeOffset.UtcNow;
            var age=now-directory.Captured;
            bool renewed=targetChecked is {} at&&at<=now&&now-at<TimeSpan.FromMinutes(2);
            if(!ReferenceEquals(Account,user)||!ReferenceEquals(current,directory)||age<TimeSpan.Zero||
               age>TimeSpan.FromMinutes(40)&&!(renewable&&(binary&&transferring||renewed)))
                throw new InvalidDataException("原稿编辑期间账号或目录已变化，暂停本集。");
        }
        var view=Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid);
        var endpoint=new Uri(Member+EditRoute);
        string Csrf()=>jar.GetCookies(endpoint)["bili_jct"]?.Value??"";
        Check();
        progress.Report(new($"核对第 {post.Episode} 话原稿编辑权限"));
        await Identity(ct);
        Check();
        var csrf=Csrf();
        if(string.IsNullOrWhiteSpace(csrf))throw Expired();
        var before=await Get(view,ct);
        Check();
        var decision=ReadEditTarget(before,post,review,expected,out var initial,out var firstCode,historicalReturn,seriesSource);
        if(firstCode is "copyright_restricted" or "rights_complaint"&&expected.State==-2&&
           preuploadStore!=null&&historicalCid==null&&ReferenceEquals(Account,user)&&ReferenceEquals(Directory,directory))
            preuploadStore.ObserveCopyrightDetail(post,review,directory,expected,ParseOwnArchive(before,post.Uid,post));
        observe?.Invoke(firstCode);
        if((seriesSource!=null||review.ReviewedRestart)&&decision==NativeEditOutcome.Unavailable){
            // A refusal can lead to a separate upload. Require a second
            // owner-side decision on the unchanged, ordered original.
            await Identity(ct);
            Check();
            var denied=await Get(view,ct);
            Check();
            if(csrf!=Csrf()||splitEdit!=null&&!splitEdit.Matches(post,review)||!SameSeriesPermissions(before,denied)||
               ReadEditTarget(denied,post,review,expected,out _,out var denialCode,null,seriesSource)!=decision||
               denialCode!=firstCode||ArchiveCopyright(Field(before,"archive"))!=ArchiveCopyright(Field(denied,"archive"))||
               N(Field(before,"archive"),"tid")!=N(Field(denied,"archive"),"tid"))return (hold,0);
            if(review.ReviewedRestart){
                var confirmed=ParseOwnArchive(denied,post.Uid,post);
                if(confirmed!=ParseOwnArchive(before,post.Uid,post))return (hold,0);
                reviewedDenial?.Invoke(confirmed,firstCode,MediaPermission(denied));
            }
        }
        if(decision is {} refusal)return (refusal,0);
        if(seriesSource!=null&&(splitEdit==null||splitEdit.RegisterSeries==null||
            splitEdit.Item.Parts?.Length!=seriesSource.Length)){
            // Changing the number of existing parts can delete material.
            // A replace flag cannot grant that separate operation or an add.
            observe?.Invoke("part_count_change_unverified");
            return (hold,0);
        }
        // An imported manual archive has no old local file fingerprint.
        // Its independent, previous CID is mandatory on BOTH preflights.
        bool SameOrigin(JsonElement data)=>retained!=null?
            retained.Valid&&WebOrigin(Field(data,"archive"))==retained&&MediaPermission(data)=="allowed":
            ArchiveCopyright(Field(data,"archive")).Code is int rights&&(historicalCid==null?rights is 1 or 2:rights==1);
        bool SameHistoricalPart(JsonElement data)=>SameOrigin(data)&&(historicalCid==null&&historicalCategory==null||
            historicalCid>0&&historicalCategory>0&&beforeSubmit!=null&&
            (review.Action==NativeReview.Repair&&expected.State is -2 or -4||
             review.Action==NativeReview.First&&review.Restricted&&review.Edit?.BeforeCid==historicalCid&&
                expected.State==0&&Store.TrafficDirectoryMatches(review,directory,DateTimeOffset.UtcNow))&&
            review.HadPublicReceipt&&N(Field(data,"videos")[0],"cid")==historicalCid&&
            N(Field(data,"archive"),"tid")==historicalCategory);
        if(!SameHistoricalPart(before)){observe?.Invoke("historical_identity_changed");return (hold,0);}
        var add=splitEdit==null?null:ExtraPartPermission(before,splitEdit.Item.Parts!.Length);
        if(add is "disabled" or "invalid"){
            observe?.Invoke(add=="disabled"?"add_video_disabled":"add_video_unverified");
            return (add=="disabled"&&retained==null?NativeEditOutcome.Unavailable:hold,0);
        }

        transferring=true;
        var path=ShelfFiles.Sample(Path.GetDirectoryName(review.Output)!,Path.GetFileName(review.Output));
        if(path!=review.Output||!path.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))return (hold,0);
        using var file=splitEdit!=null?null:new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous);
        using var media=splitEdit==null?null:await NativePartUpload.OpenAsync(splitEdit.Item,review.Digest,
            splitEdit.Db,[splitEdit.Item],CheckTransfer,progress,ct);
        long cid=0;
        string[] files;
        long[] cids;
        if(media!=null){
            files=await NativePreuploadGate.RunAsync(preuploadStore,post.Uid,
                ()=>media.TransferAsync(this,CheckTransfer,progress,ct),post);
            cids=media.TransferredCids;
            if(cids.Length!=files.Length||files.Length!=splitEdit!.Item.Parts!.Length||cids.Any(c=>c<=0)||
               cids.Distinct().Count()!=files.Length)return (hold,0);
            cid=cids[0];
        }else{
            if(file!.Length<=1024*1024||Convert.ToHexString(await SHA256.HashDataAsync(file,ct))!=review.Digest)
                throw new InvalidDataException("修订成片已变化，未替换原稿。");
            file.Position=0;
            files=[await NativePreuploadGate.RunAsync(preuploadStore,post.Uid,
                ()=>Transfer(file,CheckTransfer,progress,ct,transferredCid:id=>cid=id,preuploadStore:preuploadStore),post)];
            cids=[cid];
        }
        // Binary transfers can overlap. Only the account dispatcher grants a
        // final write, followed by a new identity, CSRF and full payload check.
        if(waitForCommit!=null)await waitForCommit(ct);
        CheckTransfer();
        await Identity(ct);
        CheckTransfer();
        if(renewable&&DateTimeOffset.UtcNow-directory.Captured>=TimeSpan.FromMinutes(39)){
            progress.Report(new($"重新核对第 {post.Episode} 话原稿、合集归属及编辑权限"));
            var began=DateTimeOffset.UtcNow;
            var bound=directory.Seasons.SingleOrDefault(s=>s.Id==post.Collection);
            if(bound is not {State:0,Complete:true}||directory.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid)))
                return (hold,0);
            var live=await ReadMembers(post.Collection,ct);
            CheckTransfer();
            if(live.Id!=bound.Id||live.Title!=bound.Title||live.OnlySection==null||
               live.Members==null||live.Count!=live.Members.Length||
               live.Members.Contains(post.Aid)!=bound.Members.Contains(post.Aid)){
                observe?.Invoke("part_or_collection_mismatch");
                return (hold,0);
            }
            targetChecked=began;
        }
        transferring=false;
        Check();
        var fresh=await Get(view,ct);
        Check();
        var repeated=ReadEditTarget(fresh,post,review,expected,out var payload,out var nextCode,historicalReturn,seriesSource);
        if(repeated!=null)observe?.Invoke(nextCode);
        if(repeated!=null||!SameHistoricalPart(fresh)||!JsonNode.DeepEquals(initial,payload)||
           csrf!=Csrf()||cid<=0||(seriesSource!=null||review.ReviewedRestart)&&!SameSeriesPermissions(before,fresh))return (hold,0);
        if(splitEdit!=null&&ExtraPartPermission(fresh,files.Length)!=add){
            observe?.Invoke("add_video_changed");return (hold,0);
        }
        var part=payload["videos"]![0]!.AsObject();
        var originalCid=part["cid"]!.GetValue<long>();
        if(cids.Contains(originalCid)||files.Contains(part["filename"]!.GetValue<string>()))return (hold,0);
        if(seriesSource!=null&&(seriesSource.Intersect(cids).Any()||files.Distinct().Count()!=files.Length||
           files.Intersect(payload["videos"]!.AsArray().Select(p=>p!["filename"]!.GetValue<string>())).Any()))return (hold,0);
        if(submittedTitle!=post.Title){
            payload["title"]=submittedTitle;
            if(seriesSource==null&&part["title"]?.GetValue<string>()==post.Title)part["title"]=submittedTitle;
        }
        if(splitEdit!=null){
            if(!splitEdit.Matches(post,review))return (hold,0);
            var videos=new JsonArray();
            for(int i=0;i<files.Length;i++){
                var prior=seriesSource==null?null:payload["videos"]![i]!;
                videos.Add(new JsonObject{
                    ["title"]=prior?["title"]?.GetValue<string>()??splitEdit.Item.Parts![i].Title,
                    ["desc"]=prior?["desc"]?.GetValue<string>()??"",["filename"]=files[i],["cid"]=cids[i]
                });
            }
            payload["videos"]=videos;
        }else{
            part["filename"]=files[0];
            part["cid"]=cid;
        }
        payload["csrf"]=csrf;
        var url=Member+EditRoute+"?t="+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+"&csrf="+Escape(csrf);
        using var request=new HttpRequestMessage(HttpMethod.Post,url){Content=JsonContent.Create(payload)};
        progress.Report(new($"正在提交第 {post.Episode} 话原稿编辑"));
        if(checkSeries!=null)await checkSeries(ct);
        Check();
        if(renewHistorical!=null){
            if(historicalCid==null||beforeSubmit==null)return (hold,0);
            renewHistorical(InspectOwnerResponse(fresh,user,post,review,expected));
            Check();
        }
        if(seriesSource!=null)splitEdit!.RegisterSeries!(cids,seriesSource);
        else if(splitEdit!=null)splitEdit.Register(cids,originalCid);
        else beforeSubmit?.Invoke(cid,originalCid);
        try{
            var reply=await Send(site,request,ct);
            JsonElement receipt;
            try{receipt=Data(reply,EditRoute);}
            catch(InvalidDataException ex)when(!RequiresPause(ex)&&!NeedsLogin(ex)&&!SingleArchiveLimit(ex)&&
                ResponseCode(ex) is >0&&(ExplicitEditRefusal(S(reply,"message"))||ExplicitEditRefusal(S(reply,"msg")))){
                if(seriesSource!=null&&(
                    new[]{"msg","message"}.Any(key=>Field(reply,key).ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)&&
                        (Field(reply,key).ValueKind!=JsonValueKind.String||S(reply,key).Length>0&&!ExplicitEditRefusal(S(reply,key))))||
                    !EditAcknowledged(reply,Field(reply,"data"),post,cid,out _,cids)))
                    return (NativeEditOutcome.Unconfirmed,cid);
                // Preserve the numeric refusal without exposing the response body.
                // Failure of the observer cannot change an explicit refusal.
                try{observe?.Invoke("edit_response_"+ResponseCode(ex)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
                catch(Exception error)when(error is IOException or InvalidDataException or TimeoutException or
                    InvalidOperationException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){}
                return (NativeEditOutcome.Unavailable,0);
            }
            if(EditAcknowledged(reply,receipt,post,cid,out bool hasIds,seriesSource==null?null:cids)){
                if(!hasIds)observe?.Invoke("accepted_without_ids");
                return (NativeEditOutcome.Submitted,cid);
            }
            observe?.Invoke("receipt_ids_mismatch");
        }catch(Exception ex)when(!RequiresPause(ex)&&!NeedsLogin(ex)&&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or TimeoutException){
            // Record a bounded platform code, never a cookie, URL, body, or upload token.
            observe?.Invoke(ResponseCode(ex) is long code?"edit_response_"+code.ToString(
                System.Globalization.CultureInfo.InvariantCulture).Replace('-','n'):
                "edit_reply_"+ex.GetType().Name);
            // Only a positive, target-specific denial can authorize fallback.
            // A lost response, changed identity or malformed reply must be read back.
        }
        return (NativeEditOutcome.Unconfirmed,cid);
    }
}
