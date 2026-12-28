using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Only an existing historical member can reconcile a generic directory label.
// Never persist the platform's private explanation, use a bound digest instead.
internal sealed record HistoricalReturnProof(long Uid,long Aid,string Bvid,long Cid,string Digest){
    internal const string Summary="目录只显示「稿件中发现问题」，原稿详情为「露点」。已核实曾公开，仅允许核对原稿短版修订。";
    internal const string Unclear="目录仅显示通用退回，详情提到「露点」，未能确认只有这一项原因。保留原稿，自动复查。";
    internal static bool Generic(DirectoryVideo row)=>row.State==-2&&
        row.Reason.TrimEnd('。','.') is "退回仅自见 · 稿件中发现问题" or "退回仅自见";
    internal bool Matches(NativeRepairItem item,long cid)=>item.CanInspect&&item.Uid==Uid&&
        item.Original.Aid==Aid&&item.Original.Bvid==Bvid&&Generic(item.Original)&&Cid>0&&Cid==cid&&
        Digest is {Length:64}&&Digest.All(char.IsAsciiHexDigit);
}

public sealed partial class NativeCreator {
    // Match the whole message. Unknown language, a second finding, a denial
    // or even a new explanation of the same kind invalidates the old proof.
    static readonly Regex SingleExposure=new(
        @"\A(?:(?:您|你)的)?(?:投稿|稿件|视频|画面|内容|作品)?(?:当中|中|内|里)?(?:有|出现了?|存在|含有|包含|涉及|疑似)?(?:人物|角色|人物角色)?露点(?:的)?(?:画面|镜头|内容|场景|情节|问题|情况)?[。.]?\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static HistoricalReturnProof? ReadHistoricalReturn(JsonElement data,NativePost post,NativeReview review,
        DirectoryVideo expected,NativeArchiveReadback detail){
        if(post is not {Stage:"历史目录核对",Sha256:"",Aid:>0,Uid:>0}||
           review is not {HadPublicReceipt:true,Action:NativeReview.Repair}||
           !HistoricalReturnProof.Generic(expected)||expected.Reason!=review.Reason||
           expected.Aid!=post.Aid||expected.Bvid!=post.Bvid||expected.Title!=post.Title||
           detail is not {State:-2,OwnerConfirmed:true,Parts:1,Cid:>0,Category:>0,Copyright:3,
                           WebOrigin.Valid:true,ReviewPending:false}||
           detail.Status.TrimEnd('。','.') is not ("退回仅自见" or "已退回" or "退回")||
           detail.Explanation.Length is 0 or >120||!SingleExposure.IsMatch(detail.Explanation)||
           MediaPermission(data)!="allowed")return null;
        var arc=Field(data,"archive");
        if(AmbiguousField(data,"archive")||AmbiguousField(arc,"had_passed")||
           WebSwitch(Field(arc,"had_passed"))!=true)return null;
        foreach(var node in new[]{arc,data,Field(arc,"audit"),Field(data,"audit"),Field(data,"videos")[0]})
            foreach(string key in new[]{"reject_reason","reason"}){
                if(AmbiguousField(node,key))return null;
                var field=Field(node,key);
                if(field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
                if(field.ValueKind!=JsonValueKind.String)return null;
                var reason=field.GetString()!.Trim();
                if(reason.Length!=0&&reason!=detail.Explanation)return null;
            }
        var digest=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            post.Uid,post.Aid,post.Bvid,post.Collection,post.Episode,post.Title,detail.Cid,
            detail.State,detail.Status,detail.Explanation,detail.WebOrigin
        }));
        return new(post.Uid,post.Aid,post.Bvid,detail.Cid.Value,Convert.ToHexString(digest));
    }
}
