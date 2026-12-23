using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeArchiveReadback(long Uid,long Aid,string Bvid,string Title,int State,string Status,string Explanation,
    int Parts,long? Duration,long? Cid,int? Category,int? Copyright,bool? CanEdit,bool Pending){
    public bool Affected=>NativeReview.TrafficAffected(State,Status)&&
        !Explanation.Contains("解除")&&!Explanation.Contains("已恢复");
    public bool Normal=>State==0&&Status is "开放浏览" or "已开放浏览"&&!Pending&&
        !Explanation.Contains("流量")&&!Explanation.Contains("限制")&&Explanation.Trim().Length==0;
}
public sealed partial class NativeCreator {
    internal static NativeArchiveReadback ParseOwnArchive(JsonElement data,long uid,NativePost post){
        var arc=Field(data,"archive");
        var videos=Field(data,"videos");
        long? mid=N(arc,"mid");
        if(uid<=0||post.Uid!=uid||mid!=null&&mid!=uid||post.Aid<=0||N(arc,"aid")!=post.Aid||
           S(arc,"bvid")!=post.Bvid||S(arc,"title")!=post.Title||string.IsNullOrWhiteSpace(post.Title)||
           N(arc,"state") is not long state||state is <int.MinValue or >int.MaxValue)
            throw new InvalidDataException("单稿详情与本账号原始回执不匹配，未变更稿件。");
        var parts=videos.ValueKind==JsonValueKind.Array?videos.GetArrayLength():0;
        var part=parts==1?videos[0]:default;
        var reason=string.Join(" · ",new[]{S(arc,"reject_reason"),S(data,"reject_reason"),S(arc,"reason"),
            S(Field(arc,"audit"),"reject_reason"),S(Field(arc,"audit"),"reason")}.Select(t=>t.Trim()).Where(s=>s!="").Distinct());
        var description=S(arc,"state_desc").Trim();
        bool pending=state!=0||N(arc,"is_auditing")>0||N(arc,"is_review")>0;
        bool? editable=N(arc,"is_edit") is not long value?null:mid==uid&&parts==1&&!pending&&value==1&&N(part,"cid")>0;
        return new(uid,post.Aid,post.Bvid,post.Title,(int)state,description,reason,parts,N(arc,"duration")??N(part,"duration"),
            N(part,"cid"),(int?)N(arc,"tid"),(int?)N(arc,"copyright"),editable,pending);
    }

    internal async Task<NativeArchiveReadback> ReadOwnArchiveAsync(NativePost post,CancellationToken ct){
        if(Account is not {} user||user.Uid!=post.Uid||post.Aid<=0||post.Bvid.Length!=12||
           !post.Bvid.StartsWith("BV",StringComparison.Ordinal)||!post.Bvid.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("缺少本账号已核实的稿件编号。");
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid),ct);
        ct.ThrowIfCancellationRequested();
        if(Account!=user)throw new InvalidDataException("读取单稿期间账号变化。");
        return ParseOwnArchive(data,user.Uid,post);
    }
}
