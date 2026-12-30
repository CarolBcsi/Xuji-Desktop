using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

internal enum RemovedArchiveResult { Uncertain, Present, Missing, Deleted, Protected }
internal enum RemovalStatus { Unknown, Public, Deleted, OwnerDeleted, Locked, Returned, Reviewing, Permission,
    Restricted, NotFound, Unavailable, Conflicting }
internal enum RemovalCode {
    Unknown, LegacyProtected, LegacyUnconfirmed, LegacyAbsent, LegacyPresent, LegacyPermission, LegacyNetwork,
    Permission, RightsComplaint, Copyright, Appeal, Sexual,
    AccountRestriction, Verification, PublishRestriction, PolicyRestriction, PlatformRestriction, Traffic, Frequency,
    AccountMismatch, Incomplete, Ambiguous, PendingReview, OwnerMismatch, Network, NotFound, Unseen, Present, Deleted,
    ApiError, ApiForbidden, ApiMissingUnknown, Locked, OwnerDeleted, DeletionConflict,
    CopyrightReturn, RetainedParts, PendingChange, RemovedSplitReturn
}
internal sealed record RemovalReasonTag(string Source,string Code,string Label);
internal sealed record RemovalEvidence(long? ApiCode,int? ArchiveState,string Status,bool Deleted,bool OwnerDeleted,
    RemovalReasonTag[] Reasons,string Summary);
internal enum RemovalTerm { CopyrightMention, CopyrightRestriction, AuthorizationRequired, RightsComplaint, Complaint,
    RepostForbidden, EditAndResubmit, RiskVerification, Violation, AccountRestriction, Sexual, OwnerDeleted, Permission }
internal readonly record struct RemovalReason(string Source,RemovalTerm Term){
    internal bool Valid=>Enum.IsDefined(Term)&&Source is "state_desc" or "reject_reason" or "data.reject_reason" or
        "reason" or "audit.reject_reason" or "audit.reason" or "message" or "msg";
    internal RemovalReasonTag Tag()=>new(Source,Term.ToString(),Term switch{
        RemovalTerm.CopyrightMention=>"提及版权",
        RemovalTerm.CopyrightRestriction=>"版权限制或侵权提示",
        RemovalTerm.AuthorizationRequired=>"要求授权或提示缺少授权",
        RemovalTerm.RightsComplaint=>"权利人投诉",
        RemovalTerm.Complaint=>"投诉或申诉",
        RemovalTerm.RepostForbidden=>"明确禁止再次投稿",
        RemovalTerm.EditAndResubmit=>"提示修改后重新投稿",
        RemovalTerm.RiskVerification=>"风险或身份验证",
        RemovalTerm.Violation=>"违规提示",
        RemovalTerm.AccountRestriction=>"账号限制",
        RemovalTerm.Sexual=>"色情或露点提示",
        RemovalTerm.OwnerDeleted=>"明确作者主动删除",
        RemovalTerm.Permission=>"查看权限不足",
        _=>"待核"
    });
}
internal readonly record struct RemovalObservation(RemovedArchiveResult Result,RemovalCode Code){
    [JsonInclude] internal long? ApiCode{get;init;}
    [JsonInclude] internal int? ArchiveState{get;init;}
    [JsonInclude] internal RemovalStatus StatusCode{get;init;}
    [JsonInclude] internal RemovalReason[]? Tags{get;init;}
    // Null identifies records made before we distinguished an old review
    // note from a current restriction. Never upgrade a cached observation.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal bool? PriorNotice{get;init;}
    // Transient only. Re-read the owner's record after review and before
    // both transport and submission. Never upgrade an old cached observation.
    [JsonIgnore] internal bool VerifiedContentDeletion {get;init;}
    internal bool OwnerDeletionOnly=>Result==RemovedArchiveResult.Deleted&&ApiCode==0&&ArchiveState==-100&&
        (Code==RemovalCode.Deleted&&StatusCode==RemovalStatus.Deleted||
         Code==RemovalCode.OwnerDeleted&&StatusCode==RemovalStatus.OwnerDeleted)&&
        Tags is {Length:<=8} tags&&tags.All(t=>t.Valid&&t.Term==RemovalTerm.OwnerDeleted);
    // Only an owner-confirmed decision about this deleted archive may
    // withdraw a previous clear-deletion observation. A transient API block,
    // missing response, or account-wide verification delay cannot do so.
    internal bool ChangedSplitProtection=>Result==RemovedArchiveResult.Protected&&ApiCode==0&&
        ArchiveState==-100&&StatusCode==RemovalStatus.Restricted&&Code is RemovalCode.CopyrightReturn or
        RemovalCode.Copyright or RemovalCode.RightsComplaint or RemovalCode.Appeal or RemovalCode.Sexual or
        RemovalCode.PublishRestriction or RemovalCode.PolicyRestriction;
    internal bool PastNoticeOnly=>PriorNotice==true&&Result==RemovedArchiveResult.Protected&&
        Code==RemovalCode.Copyright&&ApiCode==0&&ArchiveState==-100&&StatusCode==RemovalStatus.Restricted&&
        Tags is [{Source:"reject_reason",Term:RemovalTerm.CopyrightMention}];
    internal static bool MayInspectPriorNotice(string saved){
        if(saved.Length==0)return true;
        if(saved.Length is <3 or >16384)return false;
        try{
            var row=JsonSerializer.Deserialize<RemovalObservation>(saved);
            return row.PriorNotice!=false&&(row with{PriorNotice=true}).PastNoticeOnly&&JsonSerializer.Serialize(row)==saved;
        }catch(JsonException){return false;}
    }
    internal RemovalEvidence Evidence{
        get{
            var tags=(Tags??[]).Where(t=>t.Valid).Distinct().Select(t=>t.Tag()).ToArray();
            // A -100 inside an unauthenticated, pending or contradictory read is not a deletion receipt.
            bool deleted=ApiCode==0&&ArchiveState==-100&&StatusCode!=RemovalStatus.Conflicting&&
                Result is RemovedArchiveResult.Deleted or RemovedArchiveResult.Protected;
            bool author=deleted&&tags.Any(t=>t.Code=="OwnerDeleted"&&t.Source is not ("msg" or "message"));
            var status=deleted?(author?RemovalStatus.OwnerDeleted:RemovalStatus.Deleted):StatusCode;
            string summary=deleted?(author?"已确认作者主动删除（-100）":"已删除（-100），未明确删除人"):Describe(Code);
            var labels=tags.Where(t=>t.Code!="OwnerDeleted").Select(t=>t.Label).Distinct().ToArray();
            if(labels.Length>0)summary+=" · "+string.Join("、",labels);
            if(deleted&&Result==RemovedArchiveResult.Protected)
                summary+=(labels.Length==0?" · "+Describe(Code):"")+" · 保留原保护";
            return new(ApiCode,ArchiveState,status.ToString(),deleted,author,tags,summary);
        }
    }
    internal static RemovalEvidence? ReadEvidence(string saved){
        if(saved.Length is <3 or >16384)return null;
        try{
            var row=JsonSerializer.Deserialize<RemovalObservation>(saved);
            return Enum.IsDefined(row.Result)&&Enum.IsDefined(row.Code)&&Enum.IsDefined(row.StatusCode)&&
                row.Tags is not {Length:>128}&&JsonSerializer.Serialize(row)==saved?row.Evidence:null;
        }catch(JsonException){return null;}
    }
    internal RemovalCode LegacyCode=>Result switch{
        RemovedArchiveResult.Protected=>Code,
        RemovedArchiveResult.Present=>RemovalCode.LegacyPresent,
        RemovedArchiveResult.Deleted or RemovedArchiveResult.Missing=>RemovalCode.LegacyAbsent,
        _ when Code==RemovalCode.Permission=>RemovalCode.LegacyPermission,
        _ when Code==RemovalCode.Network=>RemovalCode.LegacyNetwork,
        _=>RemovalCode.LegacyUnconfirmed
    };
    internal static string Describe(RemovalCode code)=>code switch{
        RemovalCode.LegacyProtected=>"旧版缺失记录，原因待核",
        RemovalCode.LegacyUnconfirmed=>"旧版保护原因未能核实，保留原回执",
        RemovalCode.LegacyAbsent=>"旧版记录补查提示原稿缺失，等待授权核验",
        RemovalCode.LegacyPresent=>"补查仍有原稿，保留原回执",
        RemovalCode.LegacyPermission=>"补查查看权限不足，无法确认删除",
        RemovalCode.LegacyNetwork=>"补查中断或超时，无法确认删除",
        RemovalCode.Permission=>"查看权限不足，无法确认删除",
        RemovalCode.RightsComplaint=>"权利人投诉，保留保护",
        RemovalCode.Copyright=>"含版权或授权说明，保留原保护",
        RemovalCode.CopyrightReturn=>"明确版权退回。请核对版权方授权或更换题材，不自动重投。",
        RemovalCode.PendingChange=>"原稿缺失，保留已发出的操作、视频编号和档位，等待回查，不重复提交",
        RemovalCode.RemovedSplitReturn=>"原分 P 已删除，核对同集和原轮次后另投新稿。本稿通过后再退回不加长，首审退回按下一档处理",
        RemovalCode.RetainedParts=>"原分 P 回执仍保留，待核对退回原因",
        RemovalCode.Appeal=>"存在投诉或申诉，保留保护",
        RemovalCode.Sexual=>"色情或露点等内容限制，保留保护",
        RemovalCode.AccountRestriction=>"账号权限受限，保留保护",
        RemovalCode.Verification=>"身份或安全验证限制，保留保护",
        RemovalCode.PublishRestriction=>"平台限制投稿，保留保护",
        RemovalCode.PolicyRestriction=>"平台违规或资质限制，保留保护",
        RemovalCode.PlatformRestriction=>"平台权限或操作限制，保留保护",
        RemovalCode.Traffic=>"平台限流，保留保护",
        RemovalCode.Frequency=>"投稿频率限制，保留保护",
        RemovalCode.AccountMismatch=>"账号或原稿身份不符",
        RemovalCode.Incomplete=>"单稿响应不完整",
        RemovalCode.Ambiguous=>"单稿响应含义不明确",
        RemovalCode.PendingReview=>"原稿仍在审核",
        RemovalCode.OwnerMismatch=>"稿件归属未核实",
        RemovalCode.Network=>"单稿查询中断或超时",
        RemovalCode.NotFound=>"本人接口返回稿件缺失（-404），等待独立目录复核",
        RemovalCode.ApiError=>"本人接口返回业务错误，删除待核",
        RemovalCode.ApiForbidden=>"本人接口拒绝访问（-403），未确认删除",
        RemovalCode.ApiMissingUnknown=>"本人接口返回 -404，未明确稿件不存在",
        RemovalCode.Unseen=>"首次受理后尚未见到稿件",
        RemovalCode.Present=>"详情中仍有原稿",
        RemovalCode.Locked=>"本人详情显示原稿锁定，未确认删除",
        RemovalCode.Deleted=>"本人详情确认已删除（-100）",
        RemovalCode.OwnerDeleted=>"本人详情确认作者主动删除（-100）",
        RemovalCode.DeletionConflict=>"本人详情状态为 -100，删除标签或说明待核",
        _=>"单稿详情未能核实"
    };
}
internal sealed record MissingReceiptDiagnostic(long Aid,long Collection,int Episode,string Result,string Code,
    string Message,DateTimeOffset? Checked){
    public RemovalEvidence? Evidence{get;init;}
    // A confirmed return is stronger than a copyright mention in a detail response.
    internal bool ConfirmedRights{get;init;}
    // A diagnostic can outlive a changed post, or a later edit of the same AID.
    // It is a display hint only, never permission to remove or resend the post.
    internal bool Describes(NativePost post)=>Aid>0&&Aid==post.Aid&&Collection==post.Collection&&
        Episode==post.Episode&&post.Bvid.Length>0&&post.Updated!=default&&Checked is {} at&&
        at>=post.Updated&&at<=DateTimeOffset.UtcNow&&Result is not ("Unseen" or "Present");
}
internal readonly record struct RemovedReceiptReport(int Released,int Read,int Waiting){
    internal int Continued {get;init;}
    internal int Remaining {get;init;}
    internal DateTimeOffset? NextCheck {get;init;}
}

public sealed partial class NativeCreator {
    readonly SemaphoreSlim removalReadGate=new(1,1);
    internal SemaphoreSlim RemovalReadGate=>removalReadGate;
    // A 404 from a proxy, an unavailable route, or an incomplete archive is
    // not evidence. Only the owner API's typed -404 counts as a missing read.
    internal async Task<RemovedArchiveResult> ReadRemovedArchiveAsync(NativePost post,CancellationToken ct)=>
        (await ReadRemovedObservationAsync(post,ct).ConfigureAwait(false)).Result;

    static RemovalCode? ProtectedReason(string text){
        if(NativeReview.SexualReason(text))return RemovalCode.Sexual;
        if(NativeReview.RightsComplaint(text))return RemovalCode.RightsComplaint;
        if(text.Contains("版权")||text.Contains("著作权")||text.Contains("未授权")||
            text.Contains("未经授权")||text.Contains("侵权"))return RemovalCode.Copyright;
        if(text.Contains("投诉")||text.Contains("申诉"))return RemovalCode.Appeal;
        if(!NativeTrafficEdit.RestrictedReason(text))return null;
        if(text.Contains("验证")||text.Contains("驗證")||text.Contains("身份核实")||text.Contains("安全检查")||
           text.Contains("风控")||text.Contains("风险控制"))return RemovalCode.Verification;
        if(text.Contains("账号")||text.Contains("帐号")||text.Contains("账户")||text.Contains("封号")||
           text.Contains("封禁")||text.Contains("禁言")||text.Contains("登录失效"))return RemovalCode.AccountRestriction;
        if(text.Contains("投稿频率"))return RemovalCode.Frequency;
        if(text.Contains("限流"))return RemovalCode.Traffic;
        if(text.Contains("投稿")||text.Contains("上传")||text.Contains("禁投")||text.Contains("重投"))
            return RemovalCode.PublishRestriction;
        return text.Contains("资质")||text.Contains("违规")?RemovalCode.PolicyRestriction:RemovalCode.PlatformRestriction;
    }
    static bool Author(string value)=>value is "用户删除" or "用户已删除" or "用户主动删除" or "作者已删除" or
        "作者删除" or "作者主动删除" or "UP主删除" or "UP主已删除" or "UP主主动删除" or "稿件已被作者删除" or
        "稿件已被UP主删除" or "稿件已被用户删除" or "由作者删除" or "由用户删除";
    internal static bool RemovalLabel(string value){
        var label=value.Trim().TrimEnd('。','!','！');
        return label is "" or "已删除" or "稿件已删除" or "稿件已被删除" or
            "视频已删除" or "视频已被删除" or "已删除稿件" or "已删除视频"||Author(label);
    }
    // Fixed local labels only. Never derive a diagnostic from a response
    // substring, a property name supplied by the server, or a URL.
    static readonly string[] NoticeBlockers=[
        "禁止","不得","不允许","不支持","不可","不能","无法","请勿","请修改","请调整","限投","限制","受限",
        "下架","屏蔽","退稿","拒绝","不予","侵权","投诉","申诉","违规","违约","违反","争议","风险","验证",
        "授权","许可","版权方","版权人","权利人","权利方","权属","版权保护","独家","资质","不通过","不合规",
        "删除人","平台删除","版权問題","禁止轉載","未授權","著作權","限流","投稿频率","http:","https:"];
    static bool HistoricalNotice(string value,List<RemovalReasonTag>? checks){
        var compact=string.Concat(value.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)&&
            CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.Format));
        bool ok=true;
        void Reject(string code,string label){
            ok=false;
            checks?.Add(new("reject_reason",code,label));
        }
        if(compact.Length==0)Reject("EmptyNotice","规范化后说明为空");
        else if(compact.Length>512)Reject("LongNotice","规范化后说明超过 512 字符");
        else{
            if(NativeReview.PlatformHold(compact))Reject("PlatformHold","命中平台限制规则");
            if(Store.RemovedCopyrightReason(compact))Reject("CopyrightReturn","明确版权退回须核对授权");
            if(NativeReview.SexualReason(compact))Reject("SexualHold","命中色情或露点规则");
            if(NativeTrafficEdit.StillProcessing(compact))Reject("StillProcessing","命中仍在处理规则");
            foreach(var term in NoticeBlockers){
                if(!compact.Contains(term))continue;
                if(term=="http:")Reject("HttpLink","含 HTTP 链接标记");
                else if(term=="https:")Reject("HttpsLink","含 HTTPS 链接标记");
                else Reject("NoticeWord","命中阻止词「"+term+"」");
            }
        }
        return ok;
    }
    // Only a live read-only inspection supplies a diagnostic sink. It is
    // deliberately absent from RemovalObservation and the stored evidence.
    internal async Task<RemovalObservation> ReadRemovedObservationAsync(NativePost post,CancellationToken ct,
        List<RemovalReasonTag>? noticeChecks=null,string? expectedCids=null){
        long? api=null;
        int? state=null;
        var tags=new List<RemovalReason>();
        RemovalObservation Result(RemovedArchiveResult result,RemovalCode code,RemovalStatus label)=>
            new(result,code){ApiCode=api,ArchiveState=state,StatusCode=label,Tags=tags.ToArray()};
        RemovalObservation Unknown(RemovalCode code,RemovalStatus label=RemovalStatus.Unknown)=>
            Result(RemovedArchiveResult.Uncertain,code,label);
        RemovalObservation Protected(RemovalCode code)=>Result(RemovedArchiveResult.Protected,code,RemovalStatus.Restricted);
        if(Account is not {} account||post.Uid!=account.Uid||post.Aid<=0||post.Bvid is not {Length:12}||
           !post.Bvid.StartsWith("BV",StringComparison.Ordinal)||!post.Bvid.All(char.IsAsciiLetterOrDigit))
            return Unknown(RemovalCode.AccountMismatch);
        var root=await Send(site,new(HttpMethod.Get,Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid)),
            ct,allowMissing:true).ConfigureAwait(false);
        if(!ReferenceEquals(Account,account))return Unknown(RemovalCode.AccountMismatch);
        if(root.ValueKind!=JsonValueKind.Object)return Unknown(RemovalCode.Incomplete,RemovalStatus.Unavailable);
        api=N(root,"code");
        static string Clean(string text)=>text.Trim().TrimEnd('。','!','！');
        static bool PermissionDenied(string value)=>Clean(value) is "没有权限" or "无权限" or "权限不足" or
            "无权查看该稿件" or "您无权查看该稿件" or "您没有权限查看该稿件" or "没有权限查看该稿件" or "暂无查看权限" or
            "您无权限查看该稿件" or "无权限查看该稿件" or "无查看权限" or "没有查看权限" or "您没有查看权限" or
            "无权访问该稿件" or "您无权访问该稿件" or "无权限访问该稿件" or "您没有权限访问该稿件";
        // Classify each original field separately. In particular, a notice
        // in a rejection reason is not an assertion about who deleted a post.
        void Collect(string source,string raw){
            var text=Clean(raw);
            if(text.Length==0)return;
            bool Has(params string[] terms)=>terms.Any(text.Contains);
            void Add(RemovalTerm term)=>tags.Add(new(source,term));
            if(source is not ("msg" or "message")&&Author(text))Add(RemovalTerm.OwnerDeleted);
            if(PermissionDenied(text))Add(RemovalTerm.Permission);
            if(NativeReview.RightsComplaint(text)||Has("权利方投诉","著作权人投诉","著作权人提出投诉","版权方投诉"))
                Add(RemovalTerm.RightsComplaint);
            else if(Has("投诉","申诉"))Add(RemovalTerm.Complaint);
            if(Has("版权限制","版权受限","版权争议","侵犯版权","侵权","违反版权规定"))Add(RemovalTerm.CopyrightRestriction);
            else if(Has("版权","著作权"))Add(RemovalTerm.CopyrightMention);
            if(Has("未授权","未经授权","未获授权","需授权","需要授权","请提供授权","未取得授权","未获得授权",
                "需取得授权","需获得授权","请取得授权","请获得授权","请补充授权","请上传授权","请先授权",
                "未取得许可","缺少授权","缺乏授权","无法提供授权","提供版权授权","提供相关授权","授权不足"))
                Add(RemovalTerm.AuthorizationRequired);
            bool banned=Has("禁止再次投稿","禁止重新投稿","不可重新投稿","不可再次投稿","不得再次投稿","不得重新投稿",
                "禁止重投","不可重投","不得重投","请勿再次投稿","请勿重新投稿","禁止投稿","禁投","禁止上传",
                "不可再次上传","禁止再次上传","禁止重新上传","禁止修改后重新投稿","不允许修改后重新投稿",
                "不得再次上传","不允许重新投稿","不允许再次投稿","请勿重复投稿","禁止重复投稿");
            if(banned)Add(RemovalTerm.RepostForbidden);
            // These phrases are informational only. Never derive permission from a tag.
            foreach(var clause in text.Split(['。','；','！','，','\n'],StringSplitOptions.TrimEntries)){
                if(new[]{"禁止","不得","不允许","不可","不支持","不能","请勿","无法"}.Any(clause.Contains))continue;
                if(new[]{"允许修改后重新投稿","可修改后重新投稿","请修改后重新投稿","请修改后再次投稿",
                    "请修改后重新提交","请修改后再投稿","可修改后再次投稿","可以修改后重新投稿",
                    "修改后可重新投稿","修改后可以重新投稿","修改后可再次投稿","允许修改重新投稿"}
                    .Any(clause.Contains)){Add(RemovalTerm.EditAndResubmit);break;}
            }
            if(Has("风险验证","身份验证","安全验证","验证","驗證","风控","风险控制","身份核实","安全检查"))
                Add(RemovalTerm.RiskVerification);
            if(Has("违规","违反社区规定"))Add(RemovalTerm.Violation);
            if(Has("账号受限","账号冻结","封禁","禁言","账号限制","账户限制"))Add(RemovalTerm.AccountRestriction);
            if(NativeReview.SexualReason(text))Add(RemovalTerm.Sexual);
        }
        RemovalCode? AdditionalProtection()=>tags.Any(t=>t.Term==RemovalTerm.RepostForbidden)?RemovalCode.PublishRestriction:
            tags.Any(t=>t.Term==RemovalTerm.AuthorizationRequired)?RemovalCode.Copyright:
            tags.Any(t=>t.Term==RemovalTerm.Violation)?RemovalCode.PolicyRestriction:null;
        Collect("message",S(root,"message"));
        Collect("msg",S(root,"msg"));
        var notes=new[]{S(root,"message").Trim(),S(root,"msg").Trim()}.Where(s=>s!="").Distinct().ToArray();
        if(api is null)return Unknown(RemovalCode.Incomplete);
        if(api!=0){
            // Respect login, quota and risk pauses even when the response
            // contains an otherwise recognisable reason.
            if(api!=-404){
                try{_=Data(root);}
                catch(InvalidDataException ex)when(!RequiresPause(ex)&&!NeedsLogin(ex)){}
            }
            foreach(var note in notes)
                if(!PermissionDenied(note)&&ProtectedReason(note) is {} code)return Protected(code);
            if(AdditionalProtection() is {} extra)return Protected(extra);
            if(notes.Any(PermissionDenied))return Unknown(RemovalCode.Permission,RemovalStatus.Permission);
            if(api==-403)return Unknown(RemovalCode.ApiForbidden,RemovalStatus.Unavailable);
            if(api!=-404)return Unknown(RemovalCode.ApiError,RemovalStatus.Unavailable);
            if(notes.Length>1||new[]{"message","msg"}.Any(key=>Field(root,key).ValueKind is not
                (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)))
                return Unknown(RemovalCode.Ambiguous,RemovalStatus.Conflicting);
            bool absent=notes.Length==1&&Clean(notes[0]) is "稿件不存在" or "视频不存在" or "稿件已删除" or "稿件已被删除" or
                "视频已删除" or "视频已被删除" or "档案不存在" or "未找到该稿件";
            return absent&&Field(root,"data").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined?
                Result(RemovedArchiveResult.Missing,RemovalCode.NotFound,RemovalStatus.NotFound):
                Unknown(RemovalCode.ApiMissingUnknown,RemovalStatus.Unavailable);
        }
        var data=Data(root);
        if(Field(data,"archive").ValueKind!=JsonValueKind.Object)return Unknown(RemovalCode.Incomplete);
        NativeArchiveReadback row;
        try{row=ParseOwnArchive(data,post.Uid,post);}
        catch(InvalidDataException){return Unknown(RemovalCode.AccountMismatch,RemovalStatus.Conflicting);}
        if(!row.OwnerConfirmed)return Unknown(RemovalCode.OwnerMismatch);
        state=row.State;
        var archive=Field(data,"archive");
        var audit=Field(archive,"audit");
        Collect("state_desc",row.Status);
        Collect("reject_reason",S(archive,"reject_reason"));
        Collect("data.reject_reason",S(data,"reject_reason"));
        Collect("reason",S(archive,"reason"));
        Collect("audit.reject_reason",S(audit,"reject_reason"));
        Collect("audit.reason",S(audit,"reason"));
        var labels=new[]{row.Status,row.Explanation}.Concat(notes).Select(Clean).Where(t=>t!="").ToArray();
        if(state is -100 or -2 or -4&&Store.RemovedCopyrightReason(row.Explanation)&&
           !tags.Any(t=>t.Term is RemovalTerm.RightsComplaint or RemovalTerm.Complaint or RemovalTerm.Sexual or
               RemovalTerm.RepostForbidden or RemovalTerm.RiskVerification or RemovalTerm.Violation or RemovalTerm.AccountRestriction)){
            noticeChecks?.Add(new("reject_reason","CopyrightReturn","本人详情明确版权退回，保留保护"));
            var copyright=Protected(RemovalCode.CopyrightReturn) with{PriorNotice=false};
            return row.ReviewPending||state==-100&&
                (Clean(row.Status) is not ("已删除" or "稿件已删除" or "视频已删除")&&!Author(Clean(row.Status)))?
                copyright with{StatusCode=RemovalStatus.Conflicting}:copyright;
        }
        // A return notice is not a deletion, and a deletion is not permission
        // to publish. Preserve both facts for an exact, current series grant.
        bool singleMention=tags is [{Source:"reject_reason",Term:RemovalTerm.CopyrightMention}];
        if(noticeChecks!=null&&tags.Any(t=>t.Term==RemovalTerm.CopyrightMention)){
            if(state!=-100)noticeChecks.Add(new("state","NotDeleted","本人状态不是已删除"));
            if(!singleMention)noticeChecks.Add(new("tags","NotSoleNotice","不符合仅原稿退回原因提及版权的条件"));
        }
        if(state==-100&&singleMention){
            bool confirmed=true;
            void Block(string source,string code,string label){
                confirmed=false;
                noticeChecks?.Add(new(source,code,label));
            }
            if(row.ReviewPending)Block("archive","ReviewPending","审核中或审核标记不明确");
            if(Clean(row.Status) is not ("已删除" or "稿件已删除" or "视频已删除")){
                if(Field(archive,"state_desc").ValueKind is not
                    (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                    Block("state_desc","InvalidType","删除状态说明类型不符");
                else if(Clean(row.Status)=="")Block("state_desc","EmptyStatus","删除状态说明缺失或为空");
                else Block("state_desc","DifferentStatus","状态说明不属于历史说明判定接受的删除标签");
            }
            void Unique(JsonElement obj,string key,string source){
                if(AmbiguousField(obj,key))Block(source,"AmbiguousField","字段重复或大小写冲突");
            }
            Unique(root,"code","code");
            Unique(root,"data","data");
            Unique(data,"archive","archive");
            foreach(var key in new[]{"mid","aid","bvid","title","state","state_desc","reject_reason","audit","season_id"})
                Unique(archive,key,key);
            foreach(var (obj,key,source) in new[]{(archive,"reason","reason"),(data,"reject_reason","data.reject_reason"),
                    (audit,"reject_reason","audit.reject_reason"),(audit,"reason","audit.reason")}){
                Unique(obj,key,source);
                if(Field(obj,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                    Block(source,"InvalidType","附加说明类型不符");
                else if(S(obj,key).Trim()!="")Block(source,"AdditionalText","附加说明非空");
            }
            foreach(var key in new[]{"message","msg"}){
                var note=S(root,key).Trim();
                if(note!=""&&Clean(note) is not ("0" or "ok" or "OK" or "success" or "成功"))
                    Block(key,"UnrecognizedMessage","接口提示不属于已识别的成功提示");
            }
            if(confirmed||noticeChecks!=null)confirmed&=HistoricalNotice(S(archive,"reject_reason"),noticeChecks);
            if(confirmed)noticeChecks?.Add(new("reject_reason","PriorNoticeOnly","只命中历史版权说明条件，不代表有投稿许可"));
            return Protected(RemovalCode.Copyright) with{PriorNotice=confirmed};
        }
        if(expectedCids!=null&&state==-100&&!row.ReviewPending&&row.Title==post.Title&&
           row.Aid==post.Aid&&row.Bvid==post.Bvid&&row.Uid==post.Uid&&
           (Clean(row.Status) is "已删除" or "稿件已删除" or "视频已删除"||Author(Clean(row.Status)))&&
           tags.Where(t=>t.Term!=RemovalTerm.OwnerDeleted).ToArray() is [{Source:"reject_reason",Term:RemovalTerm.Sexual}]&&
           !tags.Any(t=>t.Term==RemovalTerm.OwnerDeleted&&t.Source!="state_desc")&&
           notes.All(note=>Clean(note) is "0" or "ok" or "OK" or "success" or "成功")&&
           Field(data,"videos").ValueKind is JsonValueKind.Array or JsonValueKind.Null or JsonValueKind.Undefined&&
           (row.Parts==0||row.Parts>1&&row.PartCids==expectedCids)&&
           new[]{"code","data","message","msg"}.All(key=>!AmbiguousField(root,key))&&
           new[]{"archive","videos","reject_reason"}.All(key=>!AmbiguousField(data,key))&&
           new[]{"aid","mid","bvid","state","title","season_id","reject_reason","reason","is_auditing","is_review","audit","state_desc"}
               .All(key=>!AmbiguousField(archive,key))&&
           !AmbiguousField(audit,"reject_reason")&&!AmbiguousField(audit,"reason")&&
           new[]{Field(archive,"reason"),Field(data,"reject_reason"),Field(audit,"reject_reason"),Field(audit,"reason")}
               .All(v=>v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||v.ValueKind==JsonValueKind.String&&string.IsNullOrWhiteSpace(v.GetString()))&&
           Field(archive,"reject_reason").ValueKind==JsonValueKind.String&&
           !Store.RemovedCopyrightReason(row.Explanation)&&!NativeReview.SubmissionForbidden(row.Explanation)&&
           !NativeTrafficEdit.RestrictedReason(row.Explanation)&&ProtectedReason(row.Explanation)==RemovalCode.Sexual)
            return Protected(RemovalCode.Sexual) with{VerifiedContentDeletion=true};
        foreach(var label in labels)
            if(!PermissionDenied(label)&&ProtectedReason(label) is {} restriction)return Protected(restriction);
        if(AdditionalProtection() is {} additional)return Protected(additional);
        if(labels.Any(PermissionDenied))return Unknown(RemovalCode.Permission,RemovalStatus.Permission);
        if(row.ReviewPending)return Unknown(RemovalCode.PendingReview,RemovalStatus.Reviewing);
        if(state==-4)return Result(RemovedArchiveResult.Present,RemovalCode.Locked,RemovalStatus.Locked);
        if(state!=-100)return Result(RemovedArchiveResult.Present,RemovalCode.Present,state switch{
            0 when row.Normal=>RemovalStatus.Public,-2=>RemovalStatus.Returned,_=>RemovalStatus.Unknown});
        if(expectedCids!=null&&(Field(data,"videos").ValueKind is not (JsonValueKind.Array or JsonValueKind.Null or JsonValueKind.Undefined)||
           row.Parts>0&&row.PartCids!=expectedCids||AmbiguousField(root,"code")||AmbiguousField(root,"data")||
           AmbiguousField(data,"archive")||AmbiguousField(data,"videos")||
           new[]{"aid","mid","bvid","state","title","season_id","reject_reason","reason","is_auditing","is_review","audit","state_desc"}
               .Any(key=>AmbiguousField(archive,key))))return Unknown(RemovalCode.DeletionConflict,RemovalStatus.Conflicting);
        if(!RemovalLabel(row.Status)||!RemovalLabel(row.Explanation)||
           notes.Any(note=>Clean(note) is not ("0" or "ok" or "OK" or "success" or "成功")&&!RemovalLabel(note)))
            return Unknown(RemovalCode.DeletionConflict,RemovalStatus.Conflicting);
        return Author(Clean(row.Status))||Author(Clean(row.Explanation))?
            Result(RemovedArchiveResult.Deleted,RemovalCode.OwnerDeleted,RemovalStatus.OwnerDeleted):
            Result(RemovedArchiveResult.Deleted,RemovalCode.Deleted,RemovalStatus.Deleted);
    }

    internal async Task<bool> RecheckRemovedOwner(long uid,CancellationToken ct)=>
        Account?.Uid==uid&&(await Identity(ct).ConfigureAwait(false)).Uid==uid&&Account?.Uid==uid;
}

public sealed partial class Store {
    // These are observations, not an alternative upload path. A verified
    // disappearance archives the old slot; the normal local queue, quality,
    // origin, authorization and duplicate checks still apply to a new post.
    sealed record MissingReceipt(NativePost Post,NativeReview Review,string Stamp,DateTimeOffset? First,DateTimeOffset Last,
        string PreviousResult,string Show,int Subject,int Season,Guid? SeriesChoice=null,string PreviousCode="",string Evidence=""){
        internal bool RetainParts {get;init;}
        internal bool Unsettled=>Review.PendingEdit!=null||Review.Action is "编辑已受理" or "状态待核"||
            Review.Action=="待回查"&&Review.Attempt>0;
        internal bool CopyrightProbe=>PreviousResult=="Protected"&&PreviousCode=="Copyright";
        internal bool NoticeProbe=>CopyrightProbe&&SeriesChoice!=null;
        internal bool ConfirmNotice(RemovalObservation value)=>SeriesChoice!=null&&value.PastNoticeOnly&&
            Review.PendingEdit==null&&Review.Edit==null&&!Review.HadPublicReceipt;
        internal bool DiagnosticOnly=>PreviousResult=="Protected"&&(CopyrightProbe||SeriesChoice==null);
    }
    sealed record RemovalProof(string Observed,DateTimeOffset First,DateTimeOffset Captured,string Show,int Subject,int Season){
        public Guid? SeriesChoice {get;init;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public RemovalObservation? OwnerRead {get;init;}
    }
    // After a confirmed removal, older receipts must remain available for
    // history. Only the exact already-retired chain can be excluded from an
    // unsent-claim veto. Any reappearing or unrelated archive still blocks.
    bool SeriesHistoryRetired(NativePost claim,CreatorDirectory directory,NativePost[] previous,NativeReview[] records){
        if(previous.Length!=records.Length||!MigrationTable("native_removed_receipts"))return false;
        if(ReadSeriesSplitSettings(claim.Uid,true,claim.Collection).SingleOrDefault() is not {} setting)return false;
        using var select=Cmd("""
            SELECT receipt,review,proof,confirmed FROM native_removed_receipts
            WHERE uid=$0 AND season=$1 AND ep=$2
            """,claim.Uid,claim.Collection,claim.Episode);
        using var rows=select.ExecuteReader();
        while(rows.Read()){
            if(JsonSerializer.Deserialize<RemovalProof>(rows.GetString(2)) is not {Observed:"Deleted" or "Missing"} proof||
               proof.SeriesChoice!=setting.Token||proof.Show!=setting.Show||proof.Subject!=setting.Subject||
               !ParseReceiptTime(rows.GetString(3),out var confirmed)||confirmed>=claim.Updated||
               proof.Captured>confirmed||proof.First>proof.Captured||
               proof.Observed=="Missing"&&proof.Captured-proof.First<TimeSpan.FromMinutes(2)||
               JsonSerializer.Deserialize<NativePost>(rows.GetString(0)) is not {} old||
               JsonSerializer.Deserialize<NativeReview>(rows.GetString(1)) is not {} row||
               old.Uid!=claim.Uid||old.Episode!=claim.Episode||old.Collection!=claim.Collection||
               !SeriesBacklogMatches(old,row,setting)||!FinalReceipt(old,row)||old.Updated>=proof.First)continue;
            var chain=records.ToDictionary(r=>r.Aid);
            if(directory.Videos.Any(v=>v.Aid==row.Aid||v.Bvid==row.Bvid))return false;
            while(row.Replaces!=null){
                if(row.Replaces is not {Kind:null} link||link.Subject!=setting.Subject||link.ShowId!=setting.Show||
                   link.Season!=proof.Season||!chain.Remove(link.OriginalAid,out var prior)||!RefersTo(link,prior)||
                   prior.HadPublicReceipt||prior.PendingEdit!=null||PreventAutomaticRepost(prior)||
                   previous.Count(p=>FinalReceipt(p,prior))!=1||prior.Digest!=old.Sha256||
                   directory.Videos.Any(v=>v.Aid==prior.Aid||v.Bvid==prior.Bvid))return false;
                old=previous.Single(p=>p.Aid==prior.Aid);
                row=prior;
            }
            return chain.Count==0;
        }
        return false;
    }
    // Only a verified archived identity from the same account and current
    // binding may influence how the next AID is reviewed. It never grants a post.
    internal bool PublicBeforeRemoval(NativePost post){
        if(post.Aid<=0||post.Uid<=0||!MigrationTable("native_removed_receipts"))return false;
        using var query=Cmd("""
            SELECT aid,receipt,review,proof,confirmed FROM native_removed_receipts
            WHERE uid=$0 AND season=$1 AND ep=$2 AND aid!=$3
            """,post.Uid,post.Collection,post.Episode,post.Aid);
        using var rows=query.ExecuteReader();
        var proofs=new List<RemovalProof>();
        while(rows.Read())try{
            if(!ParseReceiptTime(rows.GetString(4),out var confirmed)||confirmed>=post.Updated||
               JsonSerializer.Deserialize<RemovalProof>(rows.GetString(3)) is not
                   {Observed:"Deleted" or "Missing",Show.Length:>0,Subject:>0,Season:>0} proof||
               proof.Captured>confirmed||proof.First>proof.Captured||
               proof.Observed=="Missing"&&proof.Captured-proof.First<TimeSpan.FromMinutes(2)||
               JsonSerializer.Deserialize<NativePost>(rows.GetString(1)) is not {} old||
               old.Uid!=post.Uid||old.Collection!=post.Collection||old.Episode!=post.Episode||
               old.Aid!=rows.GetInt64(0)||old.Bvid==post.Bvid||old.Updated>=proof.First||
               JsonSerializer.Deserialize<NativeReview>(rows.GetString(2)) is not {HadPublicReceipt:true} review||
               !ReceiptIdentityMatches(old,review)||PreventAutomaticRepost(review))continue;
            proofs.Add(proof);
        }catch(JsonException){/* Legacy or incomplete records prove no prior publication. */}
        rows.Close();
        if(proofs.Count==0||Shows().Where(s=>s.Season==post.Collection.ToString(CultureInfo.InvariantCulture))
           .ToArray() is not [var owner])return false;
        int subject=NativeSubjectsFor(post.Uid).GetValueOrDefault(owner.Id);
        if(subject<=0||BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)return false;
        int season=WatchSeasonForReturn(owner,entry);
        return proofs.Any(p=>p.Show==owner.Id&&p.Subject==subject&&p.Season==season);
    }
    bool HasRemovalColumn(string name){
        using var info=Cmd("PRAGMA table_info(native_missing_receipts)");
        using var fields=info.ExecuteReader();
        while(fields.Read())if(fields.GetString(1)==name)return true;
        return false;
    }
    // Dashboard reads must also work against an older database before the
    // first workflow run. Never project the stored JSON stamp or server text.
    internal MissingReceiptDiagnostic[] MissingReceiptDiagnostics(long uid){
        if(uid<=0||!MigrationTable("native_posts"))return [];
        var known=RecordedCopyright(uid);
        MissingReceiptDiagnostic[] Rights()=>known.Select(x=>new MissingReceiptDiagnostic(x.Key,x.Value.Collection,
            x.Value.Episode,"Protected","Copyright",x.Value.Complaint?RemovalComplaintMessage:RemovalRightsMessage,
            x.Value.At){ConfirmedRights=true}).ToArray();
        if(!MigrationTable("native_missing_receipts"))return Rights();
        // Older records used CopyrightReturn for both complaints and explicit
        // returns. Recover the label from this exact receipt only. This cannot
        // change the protection flag, an episode count or an upload decision.
        var originalReview=MigrationTable("native_reviews")?
            "(SELECT r.record FROM native_reviews r WHERE r.uid=p.uid AND r.aid=p.aid AND r.season=p.season AND r.ep=p.ep)":"NULL";
        using var query=Cmd($"""
            SELECT m.aid,p.season,p.ep,m.result,m.checked,{(HasRemovalColumn("diagnostic")?"m.diagnostic":"''")},
                 {(HasRemovalColumn("evidence")?"m.evidence":"''")},CASE WHEN m.stamp LIKE 'retained/%' THEN m.stamp ELSE '' END,
                 p.bvid,p.title,p.digest,{originalReview}
            FROM native_missing_receipts m JOIN native_posts p ON p.uid=m.uid AND p.aid=m.aid
            WHERE m.uid=$0 AND m.aid>0 GROUP BY m.aid HAVING COUNT(*)=1 ORDER BY m.checked DESC,m.aid
            """,uid);
        using var rows=query.ExecuteReader();
        var records=new List<MissingReceiptDiagnostic>();
        while(rows.Read()){
            var result=rows.GetString(3);
            var stamp=rows.GetString(7);
            var retained=stamp.StartsWith("retained/",StringComparison.Ordinal);
            if(retained&&!stamp.StartsWith("retained/"+RemovalPostKey(new(uid,rows.GetInt64(1),rows.GetInt32(2),rows.GetString(9),
                rows.GetString(10),rows.GetInt64(0),rows.GetString(8),"",default))+"/",StringComparison.Ordinal))continue;
            if(result is not ("Protected" or "Missing" or "Present" or "Unseen" or
                "Uncertain" or "Uncertain2" or "Uncertain3" or "Uncertain4"))result="Uncertain";
            var raw=rows.GetString(5);
            if(!Enum.TryParse<RemovalCode>(raw,out var code)||!Enum.IsDefined(code)||code.ToString()!=raw)
                code=result=="Protected"&&raw==""?RemovalCode.LegacyProtected:RemovalCode.Unknown;
            // Older builds sometimes persisted the detail read from before the
            // final account check. Only the verified result may describe a deletion.
            var evidence=code is RemovalCode.OwnerMismatch or RemovalCode.AccountMismatch?
                null:RemovalObservation.ReadEvidence(rows.GetString(6));
            if(evidence is {Deleted:true}&&result!="Protected")evidence=null;
            var message=RemovalObservation.Describe(code);
            if(evidence!=null){
                if(code==RemovalCode.Copyright&&!evidence.Reasons.Any(tag=>tag.Code is
                    "CopyrightMention" or "CopyrightRestriction" or "AuthorizationRequired"))
                    message=evidence.Summary+" · 原记录含版权说明，仍保留保护";
                else if(result=="Protected"&&!evidence.Summary.Contains("保护"))
                    message=evidence.Summary+" · "+message;
                else if(result=="Protected"||evidence.Deleted)message=evidence.Summary;
            }
            DateTimeOffset? checkedAt=ParseReceiptTime(rows.GetString(4),out var at)?at:null;
            bool confirmedRights=known.Remove(rows.GetInt64(0),out var signal)||code==RemovalCode.CopyrightReturn;
            if(confirmedRights){
                if(signal.At!=default&&(checkedAt==null||checkedAt<signal.At)){checkedAt=signal.At;evidence=null;}
                result="Protected";code=RemovalCode.Copyright;
                bool complaint=signal.Complaint;
                if(!complaint&&!rows.IsDBNull(11)){
                    var saved=new NativePost(uid,rows.GetInt64(1),rows.GetInt32(2),rows.GetString(9),rows.GetString(10),
                        rows.GetInt64(0),rows.GetString(8),"",default);
                    try{
                        complaint=JsonSerializer.Deserialize<NativeReview>(rows.GetString(11)) is {} review&&
                            ReceiptIdentityMatches(saved,review)&&NativeReview.RightsComplaint(review.Reason);
                    }catch(JsonException){/* Keep the existing verified protection. */}
                }
                message=(evidence?.Deleted==true?evidence.Summary+" · ":"")+
                    (complaint?RemovalComplaintMessage:RemovalRightsMessage);
            }
            if(retained&&code!=RemovalCode.RemovedSplitReturn&&RetainedRemovalLabel(stamp) is {Length:>0} note){result="Protected";message+=" · "+note;}
            records.Add(new(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt32(2),result,code.ToString(),
                message,checkedAt){Evidence=evidence,ConfirmedRights=confirmedRights});
        }
        return [..records,..Rights()];
    }
    void MissingReceiptTables(long uid){
        Exec("""
        CREATE TABLE IF NOT EXISTS native_missing_receipts(
            uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,
            first_missing TEXT NOT NULL,snapshot TEXT NOT NULL,checked TEXT NOT NULL,result TEXT NOT NULL,
            diagnostic TEXT NOT NULL DEFAULT '',evidence TEXT NOT NULL DEFAULT '',
            PRIMARY KEY(uid,aid));
        CREATE TABLE IF NOT EXISTS native_removed_receipts(
            uid INTEGER NOT NULL,aid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
            receipt TEXT NOT NULL,review TEXT NOT NULL,proof TEXT NOT NULL,confirmed TEXT NOT NULL,
            PRIMARY KEY(uid,aid))
        """);
        if(!HasRemovalColumn("diagnostic"))Exec("ALTER TABLE native_missing_receipts ADD COLUMN diagnostic TEXT NOT NULL DEFAULT ''");
        if(!HasRemovalColumn("evidence"))Exec("ALTER TABLE native_missing_receipts ADD COLUMN evidence TEXT NOT NULL DEFAULT ''");
        // The old marker did not distinguish access errors from a confirmed
        // restriction. Keep its original local audit across all future probes,
        // even after a separately proven removal retires the active receipt.
        Exec("""
            CREATE TABLE IF NOT EXISTS native_legacy_missing_protection(
              uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,
              first_missing TEXT NOT NULL,snapshot TEXT NOT NULL,checked TEXT NOT NULL,
              result TEXT NOT NULL,diagnostic TEXT NOT NULL,PRIMARY KEY(uid,aid));
            INSERT OR IGNORE INTO native_legacy_missing_protection
              SELECT uid,aid,stamp,first_missing,snapshot,checked,result,diagnostic
              FROM native_missing_receipts WHERE uid=$0 AND result='Protected' AND diagnostic IN
                ('','LegacyProtected','LegacyUnconfirmed','LegacyAbsent','LegacyPresent','LegacyPermission','LegacyNetwork')
            """,uid);
    }

    static bool PreventAutomaticRepost(NativeReview row)=>row.SingleSplit!=null||
        row.Action is NativeReview.Stop or NativeReview.SexualHold or "身份待核" or "同集历史稿件待核" or "末次投稿回执待核"||
        NativeTrafficEdit.RestrictedReason(row.Reason)||NativeReview.SexualReason(row.Reason,row.HadPublicReceipt)||
        row.Reason.Contains("版权")||row.Reason.Contains("著作权")||row.Reason.Contains("投诉")||row.Reason.Contains("申诉")||
        row.Reason.Contains("未授权")||row.Reason.Contains("不可投稿")||
        row.BeforeRestart is {Action:NativeReview.Stop or NativeReview.SexualHold};

    static TimeSpan RemovalDelay(string result)=>TimeSpan.FromMinutes(result switch{
        "Missing"=>2,"Uncertain"=>5,"Uncertain2"=>15,"Uncertain3"=>30,"Uncertain4"=>60,
        "Unseen"=>30,"Present"=>30,_=>5
    });
    static string NextRemovalResult(RemovedArchiveResult result,bool seen,string previous)=>result switch{
        RemovedArchiveResult.Missing when !seen=>"Unseen",
        RemovedArchiveResult.Uncertain=>previous switch{
            "Uncertain"=>"Uncertain2","Uncertain2"=>"Uncertain3","Uncertain3" or "Uncertain4"=>"Uncertain4",_=>"Uncertain"
        },
        _=>result.ToString()
    };
    sealed record RemovalBatch(MissingReceipt[] Due,int Waiting,DateTimeOffset? Next);
    RemovalBatch DeletedCandidates(long uid,CreatorDirectory data,NativeAutoSlot grant,bool reset,
        IReadOnlySet<long>? only=null){
        var byAid=data.Videos.Select(x=>x.Aid).ToHashSet();
        var byBvid=data.Videos.Select(x=>x.Bvid).ToHashSet(StringComparer.Ordinal);
        var posts=NativePosts(uid);
        var missing=posts.Where(p=>p.Aid>0&&(only==null||only.Contains(p.Aid))&&p.Updated!=default&&p.Updated<data.Captured&&
            !byAid.Contains(p.Aid)&&!byBvid.Contains(p.Bvid)&&
            p.Stage is "已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核").ToArray();
        if(missing.Length==0&&!MigrationTable("native_missing_receipts"))return new([],0,null);
        if(reset)MissingReceiptTables(uid);
        var pending=new Dictionary<long,(string Stamp,string First,string Snapshot,string Checked,string Result,string Code,string Evidence)>();
        using(var query=Cmd("SELECT aid,stamp,first_missing,snapshot,checked,result,diagnostic,evidence FROM native_missing_receipts WHERE uid=$0",uid))
        using(var rows=query.ExecuteReader())
            while(rows.Read())pending[rows.GetInt64(0)]=(rows.GetString(1),rows.GetString(2),rows.GetString(3),rows.GetString(4),rows.GetString(5),rows.GetString(6),rows.GetString(7));
        if(missing.Length==0){
            if(reset&&pending.Count>0)Exec("DELETE FROM native_missing_receipts WHERE uid=$0 AND result!='Protected'",uid);
            return new([],0,null);
        }
        var owners=Shows().ToDictionary(x=>x.Id);
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var ordinals=new Dictionary<string,int>();
        var scope=grant.Approved.Where(x=>x.Collection!="").ToDictionary(x=>x.Collection);
        var groups=data.Seasons.ToDictionary(g=>g.Id);
        var aliases=NativeAlias.Index(this,data);
        var reviews=NativeReviews(uid);
        var knownRights=RecordedCopyright(uid);
        var blocks=ReviewBlocks();
        var removed=ManualUploadQueue(uid).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
        var protectedIds=ProtectedForCleanup(uid);
        var prohibited=HistoricalProhibitions(uid).Where(p=>p.Proof.Prohibited)
            .Select(p=>(p.Collection,p.Episode,p.ShowId,p.Subject)).ToHashSet();
        var archived=new HashSet<long>();
        using(var query=Cmd("SELECT aid FROM native_removed_receipts WHERE uid=$0",uid))
        using(var rows=query.ExecuteReader())while(rows.Read())archived.Add(rows.GetInt64(0));
        var legacyIds=new HashSet<long>();
        using(var query=Cmd("SELECT aid FROM native_legacy_missing_protection WHERE uid=$0",uid))
        using(var rows=query.ExecuteReader())while(rows.Read())legacyIds.Add(rows.GetInt64(0));
        var reservations=PendingHistoricalEdits(uid).Select(x=>(x.Target.Collection,x.Target.Episode))
            .Concat(PendingHistoricalReposts(uid).Select(x=>(x.Target.Collection,x.Target.Episode))).ToHashSet();
        var choices=new List<MissingReceipt>();
        var splitSeries=ReadSeriesSplitSettings(uid,true).ToDictionary(p=>p.Collection);
        NativePost[]? priorReceipts=null;
        foreach(var post in missing){
            if(archived.Contains(post.Aid))continue;
            var priorCheck=pending.GetValueOrDefault(post.Aid);
            // A newly confirmed prohibition wins permanently, even for an
            // older AID that had an inconclusive legacy observation.
            bool copyrightProbe=priorCheck.Result=="Protected"&&priorCheck.Code=="Copyright"&&
                RemovalObservation.MayInspectPriorNotice(priorCheck.Evidence);
            if(!copyrightProbe&&priorCheck.Result=="Protected"&&priorCheck.Code is not ("" or "LegacyProtected" or "LegacyUnconfirmed" or
                "LegacyAbsent" or "LegacyPresent" or "LegacyPermission" or "LegacyNetwork"))continue;
            string key=post.Collection.ToString(CultureInfo.InvariantCulture);
            if(!scope.TryGetValue(key,out var owner)||!owners.TryGetValue(owner.Show,out var show)||
               !groups.TryGetValue(post.Collection,out var group)||group.State!=0||!aliases.TryGetValue(key,out var names)||
               !new NativeAlias.Names(show.Site,names).Exact(group.Title)||SeriesUploadHeld(owner.Show)||
               protectedIds.Contains(post.Aid)||!ValidRevisionDigest(post.Sha256)||post.Episode is <1 or >99999||
               posts.Count(p=>p.Aid==post.Aid||p.Bvid==post.Bvid)!=1)continue;
            var same=reviews.Where(r=>r.Aid==post.Aid||r.Bvid==post.Bvid).ToArray();
            if(same is not [var row]||!ReceiptIdentityMatches(post,row))continue;
            // An episode vote and a publishing restriction have different
            // lifetimes. Never allow a series grant to bypass the latter.
            if(knownRights.ContainsKey(post.Aid)||RemovedCopyrightReason(row.Reason)){
                if(reset&&priorCheck.Result!="Protected"){
                    var mark=RetainRemovalParts(post,row,owner.Show,owner.Subject)??"retained/"+RemovalPostKey(post)+"/rights";
                    Exec("""
                        INSERT OR REPLACE INTO native_missing_receipts
                            (uid,aid,stamp,first_missing,snapshot,checked,result,diagnostic,evidence)
                        VALUES($0,$1,$2,'',$3,$4,'Protected','CopyrightReturn','')
                        """,uid,post.Aid,mark,data.Captured.ToString("O"),DateTimeOffset.UtcNow.ToString("O"));
                    pending.Remove(post.Aid);
                }
                continue;
            }
            if(row.SeriesRound!=null){
                if(priorCheck.Result=="Protected"||row.Edit!=null||row.Action==NativeReview.SexualHold||
                   row.WebOrigin!=null||row.SingleSplit!=null||row.ReviewedRestart||NativeReview.SubmissionForbidden(row.Reason)||
                   grant.IsClaiming(post.Collection,post.Episode)||removed.Contains((key,post.Episode))||
                   reservations.Contains((post.Collection,post.Episode))||data.Videos.Any(v=>v.Title==post.Title)||
                   data.Seasons.Any(g=>g.Members.Contains(post.Aid))||
                   RetainRemovalParts(post,row,owner.Show,owner.Subject) is not {} retained)continue;
                var matching=priorCheck.Stamp==retained;
                DateTimeOffset? absent=matching&&priorCheck.Result=="Missing"&&ParseReceiptTime(priorCheck.First,out var firstRead)&&
                    firstRead>=post.Updated&&data.Captured-firstRead<=TimeSpan.FromDays(2)?firstRead:null;
                choices.Add(new(post,row,retained,absent,
                    matching&&ParseReceiptTime(priorCheck.Checked,out var lastRead)?lastRead:default,
                    matching?priorCheck.Result:"",owner.Show,owner.Subject,row.SeriesRound.Season){RetainParts=true});
                continue;
            }
            if(row.WebOrigin!=null||row.SingleSplit!=null||
               row.Split!=null||row.RestartAid!=0||row.Attempt<0||row.Restricted||row.Edit?.Monitoring==true||
               row.Action is not (NativeReview.First or NativeReview.Second or NativeReview.Public or NativeReview.Repair or NativeReview.Stop or "待回查" or "编辑已受理" or "状态待核")||
               row.Action==NativeReview.First&&row.Attempt!=0||row.Action==NativeReview.Second&&row.Attempt!=1||
               row.Action==NativeReview.Public&&!row.Passed||
               row.Reason==NativeReview.ConfirmedRemoval||row.BeforeRestart!=null)continue;
            Guid? selection=null;
            if(splitSeries.TryGetValue(post.Collection,out var policy)){
                if(policy.Show!=owner.Show||policy.Subject!=owner.Subject)continue;
                if(SeriesBacklogMatches(post,row,policy)&&
                   SeriesReturnEligible(post,row,reviews,priorReceipts??=PreviousForCleanup(uid)))
                    selection=policy.Token;
                // An ambiguous or changed return cannot fall through to an
                // ordinary revision while the series is set to split.
                if(selection==null&&row.Action is NativeReview.First or NativeReview.Second or NativeReview.Stop)continue;
            }
            if(row.Action==NativeReview.Stop&&selection==null)continue;
            if(copyrightProbe&&priorCheck.Evidence!=""&&selection==null)continue;
            if(selection!=null&&(data.Seasons.Any(g=>g.Members.Contains(post.Aid))||
                ManualSeasonExclusions(uid).Contains((post.Collection,post.Aid))||
                ActiveSeriesSplit(uid,owner.Show,owner.Subject,post.Collection)?.Token!=selection))continue;
            if(!copyrightProbe&&legacyIds.Contains(post.Aid)&&selection==null&&
               !(priorCheck.Result=="Protected"&&priorCheck.Code==""))continue;
            if(row.PendingEdit is {} edit&&(edit.Sent==default||edit.Sent>=data.Captured||edit.TargetCids()==null)||
               row.Edit is {} traffic&&(!traffic.Matches(row)||traffic.Started>=data.Captured))continue;
            // Never turn an existing multi-part selection or a broken
            // manifest into a new single-part upload merely because it vanished.
            if(PartMembershipManifest(post)!=null)continue;
            // Evaluate() checks the proposed episode number against all live
            // titles. The retired receipt must separately prove its own show.
            var original=post.Title.Normalize(NormalizationForm.FormKC);
            var marks=NativeOrder.Labels.Matches(original);
            if(marks.Count!=1||!NativeOrder.TryNumber(marks[0],out int number)||number!=post.Episode)continue;
            if(!new NativeAlias.Names(show.Site,names).Exact(NativeOrder.Labels.Replace(original,""))){
                if(!OmittedTerminalPeriod(show,owners.Values,data,group,original))continue;
                names=[..names,show.Site[..^1]];
            }
            var item=new CreatorQueueItem(0,key,show.Site,post.Episode,post.Title,"receipt","done","pending",false,false,false,false,null,true);
            int ep=post.Episode;
            if(grant.IsClaiming(post.Collection,ep)||removed.Contains((key,ep))||reservations.Contains((post.Collection,ep))||
               prohibited.Contains((post.Collection,ep,owner.Show,owner.Subject))||
               blocks.Any(h=>h.Show==owner.Show&&(h.Episode==0||h.Episode==ep))||
               posts.Any(p=>p!=post&&p.Collection==post.Collection&&p.Episode==ep)||
               reviews.Any(r=>r.Collection==post.Collection&&r.Episode==ep&&(
                   (r!=row||selection==null)&&PreventAutomaticRepost(r)||
                   selection!=null&&(r.HadPublicReceipt||r.Edit!=null||r.PendingEdit!=null||protectedIds.Contains(r.Aid)||
                       NativeTrafficEdit.RestrictedReason(r.Reason)||NativeReview.SexualReason(r.Reason,r.HadPublicReceipt))||
                   r.Aid!=post.Aid&&(r.PendingEdit!=null||byAid.Contains(r.Aid)||byBvid.Contains(r.Bvid))))||
               CreatorDirectoryPlan.Evaluate(data,item,aliases:names).Action!="已匹配")continue;
            if(!calendar.TryGetValue(owner.Subject,out var entry))continue;
            if(!ordinals.TryGetValue(owner.Show,out var season))ordinals[owner.Show]=season=WatchSeasonForReturn(show,entry);
            if(season<=0)continue;
            if(selection!=null&&(IsReviewBlocked(owner.Show,season,ep)||!ReceptionRule(owner.Show,season).Includes(ep)))continue;
            var stamp=JsonSerializer.Serialize(new{post,owner.Show,owner.Subject,season,review=row});
            if(selection.HasValue)stamp+="/series/"+selection.Value.ToString("N");
            DateTimeOffset? first=null;
            DateTimeOffset last=default;
            string previous="";
            if(pending.TryGetValue(post.Aid,out var saved)&&(saved.Stamp==stamp||saved.Result=="Protected")){
                previous=saved.Result;
                if(saved.Result=="Missing"&&ParseReceiptTime(saved.First,out var prior)&&prior>=post.Updated&&
                   data.Captured-prior<=TimeSpan.FromDays(2))first=prior;
                if(ParseReceiptTime(saved.Checked,out var check))last=check;
            }
            choices.Add(new(post,row,stamp,first,last,previous,owner.Show,owner.Subject,season,selection,saved.Code??"",saved.Evidence??""));
        }
        if(reset){
            var ids=choices.Select(p=>p.Post.Aid).ToHashSet();
            foreach(var aid in pending.Keys.Where(aid=>!ids.Contains(aid)&&pending[aid].Result!="Protected"))
                Exec("DELETE FROM native_missing_receipts WHERE uid=$0 AND aid=$1",uid,aid);
        }
        var now=DateTimeOffset.UtcNow;
        DateTimeOffset? next=null;
        var due=new List<MissingReceipt>();
        foreach(var candidate in choices){
            if(!reset||!pending.TryGetValue(candidate.Post.Aid,out var saved)||
               (!ParseReceiptTime(saved.Snapshot,out var seen)||data.Captured>seen)&&
               (candidate.DiagnosticOnly&&(!candidate.NoticeProbe||saved.Evidence=="")||
                saved.Stamp!=candidate.Stamp||now-candidate.Last>=RemovalDelay(saved.Result))){
                due.Add(candidate);
                continue;
            }
            var when=candidate.Last==default?now.AddMinutes(5):candidate.Last+RemovalDelay(saved.Result);
            if(next==null||when<next)next=when;
        }
        // Share the four-call cap. When both queues are busy, give new
        // decisions three places and the oldest legacy diagnosis one.
        var sorted=due.OrderBy(c=>c.Last).ThenBy(c=>c.Post.Updated).ThenBy(c=>c.Post.Aid).ToList();
        var legacy=sorted.FirstOrDefault(c=>c.DiagnosticOnly);
        if(legacy!=null){
            sorted=sorted.OrderBy(c=>c.DiagnosticOnly).ToList();
            sorted.Remove(legacy);
            sorted.Insert(Math.Min(3,sorted.Count(c=>!c.DiagnosticOnly)),legacy);
        }
        return new(sorted.ToArray(),choices.Count,next);
    }
    internal async Task<RemovedReceiptReport> RecoverDeletedReceiptsAsync(NativeCreator active,long uid,
        CreatorDirectory data,NativeAutoSlot? grant,CancellationToken ct){
        if(!active.RemovalReadGate.Wait(0,ct))return default;
        try{return await RecoverDeletedReceiptsCore(active,uid,data,grant,ct);}
        finally{active.RemovalReadGate.Release();}
    }
    async Task<RemovedReceiptReport> RecoverDeletedReceiptsCore(NativeCreator active,long uid,
        CreatorDirectory data,NativeAutoSlot? grant,CancellationToken ct){
        bool Current()=>uid>0&&active.Account?.Uid==uid&&ReferenceEquals(active.Directory,data)&&
            active.MemberChecks is {Reused:0} checks&&checks.Read==data.Seasons.Length&&
            grant is {Continuous:true}&&grant.SameScope(this,uid,DateTimeOffset.UtcNow);
        ct.ThrowIfCancellationRequested();
        if(!Current()||!NativeRepairPlan.Complete(data)||!MigrationTable("native_posts"))return default;
        var batch=Atomic(()=>DeletedCandidates(uid,data,grant!,true));
        var work=batch.Due;
        if(work.Length==0)return new(0,0,batch.Waiting){NextCheck=batch.Next};
        var reads=new Dictionary<long,RemovalObservation>();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        bool Soft(Exception ex)=>!ct.IsCancellationRequested&&!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or TimeoutException;
        foreach(var candidate in work.Take(4)){
            if(!Current()||budget.IsCancellationRequested)break;
            RemovalObservation result;
            try{
                if(reads.Count>0){
                    try{await Task.Delay(500,budget.Token);}
                    catch(OperationCanceledException)when(!ct.IsCancellationRequested){break;}
                }
                if(!Current()||budget.IsCancellationRequested)break;
                // Without an exact backlog grant, permit only one diagnostic
                // read. A later explicit series grant still needs fresh proof.
                // A series notice requires a fresh owner response and another
                // identity check. Do not consume the existing record up front.
                if(candidate.CopyrightProbe&&!candidate.NoticeProbe){
                    // 0.56.32 recorded a copyright signal without the archive
                    // state. Consume exactly one GET, never alter the decision.
                    using var mark=Cmd("""
                        UPDATE native_missing_receipts SET evidence='{}'
                        WHERE uid=$0 AND aid=$1 AND result='Protected' AND diagnostic='Copyright' AND evidence=''
                        """,uid,candidate.Post.Aid);
                    if(mark.ExecuteNonQuery()!=1)continue;
                }else if(candidate.DiagnosticOnly&&!candidate.NoticeProbe){
                    using var reserve=Cmd("""
                        UPDATE native_missing_receipts SET diagnostic='LegacyUnconfirmed'
                        WHERE uid=$0 AND aid=$1 AND result='Protected' AND diagnostic=''
                        """,uid,candidate.Post.Aid);
                    if(reserve.ExecuteNonQuery()!=1)continue;
                }
                result=await active.ReadRemovedObservationAsync(candidate.Post,budget.Token,expectedCids:candidate.Review.SeriesRound?.Cids);
            }catch(Exception e)when(Soft(e)){
                result=new(RemovedArchiveResult.Uncertain,e is JsonException or InvalidDataException?
                    RemovalCode.Incomplete:RemovalCode.Network);
            }
            reads[candidate.Post.Aid]=result;
        }
        ct.ThrowIfCancellationRequested();
        if(!Current()||reads.Count==0)return default;
        bool verified=false;
        if(work.Take(4).Any(c=>reads.TryGetValue(c.Post.Aid,out var read)&&
            (c.ConfirmNotice(read)||(c.RetainParts||read.Code==RemovalCode.CopyrightReturn)&&read.Evidence.Deleted||
             !c.DiagnosticOnly&&read.Result is RemovedArchiveResult.Deleted or RemovedArchiveResult.Missing))){
            try{verified=await active.RecheckRemovedOwner(uid,budget.Token);}
            catch(Exception e)when(Soft(e)){}
        }
        ct.ThrowIfCancellationRequested();
        if(!Current()||!NativeRepairPlan.Complete(data))return default;
        return Atomic(()=>{
            if(!Current())return default(RemovedReceiptReport);
            var now=DateTimeOffset.UtcNow;
            var current=DeletedCandidates(uid,data,grant!,false,reads.Keys.ToHashSet()).Due.ToHashSet();
            int released=0,continued=0,protectedCount=0;
            var next=batch.Next;
            foreach(var request in work.Take(4)){
                var post=request.Post;
                if(!reads.TryGetValue(post.Aid,out var response))continue;
                if(!verified&&(request.RetainParts||response.Code==RemovalCode.CopyrightReturn)&&response.Evidence.Deleted)
                    response=response with{StatusCode=RemovalStatus.Conflicting};
                bool confirmedNotice=request.ConfirmNotice(response);
                if(request.NoticeProbe){
                    if(!current.Contains(request))continue;
                    if(response.Result==RemovedArchiveResult.Uncertain||confirmedNotice&&!verified){
                        // A transient read error must not erase the reason or
                        // downgrade protection. Retry only after a fresh scan.
                        Exec("UPDATE native_missing_receipts SET checked=$0,snapshot=$1,stamp=$2 WHERE uid=$3 AND aid=$4",
                            now.ToString("O"),data.Captured.ToString("O"),request.Stamp,uid,post.Aid);
                        var due=now+RemovalDelay("Protected");
                        if(next==null||due<next)next=due;
                        continue;
                    }
                }
                if(request.DiagnosticOnly&&!confirmedNotice){
                    protectedCount++;
                    if(!NativePosts(uid).Contains(post))continue;
                    var reason=request.CopyrightProbe&&response.Result!=RemovedArchiveResult.Protected?
                        RemovalCode.Copyright:response.LegacyCode;
                    using var update=Cmd("""
                        UPDATE native_missing_receipts SET diagnostic=$0,checked=$1,evidence=$4,
                            stamp=CASE WHEN $0='CopyrightReturn' THEN $7 ELSE stamp END
                        WHERE uid=$2 AND aid=$3 AND result='Protected' AND diagnostic=$5 AND evidence=$6
                        """,reason.ToString(),now.ToString("O"),uid,post.Aid,JsonSerializer.Serialize(response),
                        request.CopyrightProbe?"Copyright":"LegacyUnconfirmed",request.NoticeProbe?request.Evidence:request.CopyrightProbe?"{}":"",
                        "retained/"+RemovalPostKey(post)+"/rights");
                    if(update.ExecuteNonQuery()==1)
                        Event("NATIVE_REMOVAL_READ",$"{post.Collection} E{post.Episode} · AID {post.Aid} · "+
                            (request.CopyrightProbe?response.Evidence.Summary+" · 原版权保护保留":RemovalObservation.Describe(reason))+"，保留原回执");
                    continue;
                }
                if(!current.Contains(request))continue;
                var (observed,code)=response;
                if(confirmedNotice&&verified)(observed,code)=(RemovedArchiveResult.Deleted,RemovalCode.Deleted);
                if(!verified&&observed is RemovedArchiveResult.Deleted or RemovedArchiveResult.Missing)
                    (observed,code)=(RemovedArchiveResult.Uncertain,RemovalCode.OwnerMismatch);
                var first=request.First??data.Captured;
                bool seen=request.RetainParts||request.SeriesChoice!=null||post.Stage!="已受理"||request.Review is {Passed:true} or {PendingEdit:not null} or
                    {Action:NativeReview.First or NativeReview.Second or NativeReview.Repair or NativeReview.Public};
                // Two independent, separated account snapshots and two owner
                // responses are needed for a vanished, once-visible post.
                // Never infer deletion for a fresh, not-yet-visible receipt.
                // A sent edit is not released by absence, even if accepted:
                // the replacement CIDs have not yet been confirmed. Keep the
                // original record untouched, including its next attempt.
                if((request.Unsettled||request.RetainParts)&&(observed==RemovedArchiveResult.Deleted||
                   observed==RemovedArchiveResult.Missing&&request.First!=null&&data.Captured-first>=TimeSpan.FromMinutes(2))){
                    code=request.Unsettled?RemovalCode.PendingChange:
                        verified&&response.OwnerDeletionOnly&&HasCorrectableSplitProof(post,request.Review)?
                            RemovalCode.RemovedSplitReturn:RemovalCode.RetainedParts;
                    observed=RemovedArchiveResult.Protected;
                }
                if(observed!=RemovedArchiveResult.Deleted&&!(observed==RemovedArchiveResult.Missing&&seen&&
                   request.First!=null&&data.Captured-first>=TimeSpan.FromMinutes(2))){
                    string marker=NextRemovalResult(observed,seen,request.PreviousResult);
                    if(observed==RemovedArchiveResult.Protected)protectedCount++;
                    else{
                        var due=now+RemovalDelay(marker);
                        if(next==null||due<next)next=due;
                    }
                    if(marker=="Unseen")code=RemovalCode.Unseen;
                    Exec("""
                        INSERT OR REPLACE INTO native_missing_receipts
                            (uid,aid,stamp,first_missing,snapshot,checked,result,diagnostic,evidence)
                            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
                        """,uid,post.Aid,code==RemovalCode.CopyrightReturn&&!request.RetainParts?
                            "retained/"+RemovalPostKey(post)+"/rights":request.Stamp,observed==RemovedArchiveResult.Missing?first.ToString("O"):"",
                            data.Captured.ToString("O"),now.ToString("O"),marker,code.ToString(),
                            code==RemovalCode.OwnerMismatch?"":JsonSerializer.Serialize(response));
                    var why=observed==RemovedArchiveResult.Protected?response.Evidence.Summary:RemovalObservation.Describe(code);
                    if(marker!=request.PreviousResult||code.ToString()!=request.PreviousCode)
                        Event("NATIVE_REMOVAL_READ",$"{post.Collection} E{post.Episode} · AID {post.Aid} · {why}，保留原回执");
                    continue;
                }
                if(request.RetainParts||request.Unsettled||!Current()||!grant!.HasCollection(post.Collection)||grant.IsClaiming(post.Collection,post.Episode))continue;
                using(var saved=Cmd("""
                    INSERT OR IGNORE INTO native_removed_receipts VALUES($0,$1,$2,$3,$4,$5,$6,$7)
                    """,uid,post.Aid,post.Collection,post.Episode,JsonSerializer.Serialize(post),JsonSerializer.Serialize(request.Review),
                        JsonSerializer.Serialize(new RemovalProof(observed.ToString(),first,data.Captured,
                            request.Show,request.Subject,request.Season){SeriesChoice=request.SeriesChoice,OwnerRead=response}),now.ToString("O")))
                    if(saved.ExecuteNonQuery()!=1)continue;
                var prior=request.Review;
                if(request.SeriesChoice==null&&prior.Action is NativeReview.First or NativeReview.Second or NativeReview.Repair){
                    // Deletion does not start a new review cycle. Retain the
                    // original AID and attempt until ArchivePrevious consumes
                    // it together with a checked replacement receipt.
                    WriteReview(prior with{Reason=NativeReview.ConfirmedRemoval});
                    continued++;
                    Event("NATIVE_RECEIPT_REMOVED",$"{post.Collection} E{post.Episode} · AID {post.Aid} · "+
                        (observed==RemovedArchiveResult.Missing?"两次独立核实原稿缺失（-404）":RemovalObservation.Describe(code))+
                        $"且无同集，保留审核记录，接续{prior.Action}");
                }else{
                    Exec("""
                        DELETE FROM native_posts WHERE uid=$0 AND aid=$1 AND bvid=$2 AND season=$3 AND ep=$4 AND digest=$5
                        """,uid,post.Aid,post.Bvid,post.Collection,post.Episode,post.Sha256);
                    Exec("DELETE FROM native_reviews WHERE uid=$0 AND aid=$1",uid,post.Aid);
                    Event("NATIVE_RECEIPT_REMOVED",$"{post.Collection} E{post.Episode} · AID {post.Aid} · "+
                        (observed==RemovedArchiveResult.Missing?"两次独立核实原稿缺失（-404）":RemovalObservation.Describe(code))+
                        (confirmedNotice?"，旧退回仅含版权说明":"")+"且无同集，保留历史"+
                        (request.SeriesChoice!=null?"，按用户整部分 P 设置重新排片":"并按当前方案重新排片"));
                }
                Exec("DELETE FROM native_missing_receipts WHERE uid=$0 AND aid=$1",uid,post.Aid);
                released++;
            }
            return new RemovedReceiptReport(released,reads.Count,batch.Waiting-released-protectedCount){
                Continued=continued,Remaining=work.Length-reads.Count,NextCheck=next};
        });
    }
}
