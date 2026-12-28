using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeArchiveReadback(long Uid,long Aid,string Bvid,string Title,int State,string Status,string Explanation,
    int Parts,long? Duration,long? Cid,int? Category,int? Copyright,bool? CanEdit,bool Pending){
    // Pending historically also means "not public". A terminal return is
    // usable only if the owner response is not explicitly under review.
    internal bool? Auditing{get;init;}
    internal bool OwnerConfirmed{get;init;}
    internal NativeWebOrigin? WebOrigin{get;init;}
    // A private archive may omit its owner field. An independent account
    // check can corroborate only a specific pending replacement on this post.
    internal bool OwnerOmitted{get;init;}
    internal NativeEditReceipt? CorroboratedEdit{get;init;}
    // A multipart response deliberately has no single Cid. The actual ordered
    // list is kept separate so a single-part caller cannot accept its head.
    internal string? PartCids{get;init;}
    internal bool PendingTargetsMatch(NativeEditReceipt edit){
        if(edit.TargetCids() is not {} ids||ids.Length!=Parts||
           State==0&&Pending||State is -2 or -4&&ReviewPending)return false;
        if(edit.PartCids!=null&&State is not (0 or -1 or -2 or -4 or -6 or -30 or -60))return false;
        return Parts==1?Cid==edit.Cid&&PartCids==null:
            Cid==null&&edit.PartCids!=null&&PartCids==edit.PartCids;
    }
    internal bool ReviewPending=>Auditing??Pending;
    public bool Affected=>NativeReview.TrafficAffected(State,Status)&&
        !Explanation.Contains("解除")&&!Explanation.Contains("已恢复");
    public bool Normal=>State==0&&Status is "开放浏览" or "已开放浏览"&&!Pending&&
        !Explanation.Contains("流量")&&!Explanation.Contains("限制")&&Explanation.Trim().Length==0;
}
public sealed partial class NativeCreator {
    static bool ArchiveUnderReview(JsonElement arc){
        static bool Clear(JsonElement value)=>value.ValueKind is JsonValueKind.Undefined or JsonValueKind.False||
            value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var number)&&number==0;
        return !Clear(Field(arc,"is_auditing"))||!Clear(Field(arc,"is_review"));
    }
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
        bool auditing=ArchiveUnderReview(arc);
        bool pending=state!=0||auditing;
        bool? editable=N(arc,"is_edit") is not long value?null:mid==uid&&parts==1&&!pending&&value==1&&N(part,"cid")>0;
        bool Consistent(JsonElement item)=>
            (Field(item,"mid").ValueKind==JsonValueKind.Undefined||N(item,"mid")==uid)&&
            (Field(item,"aid").ValueKind==JsonValueKind.Undefined||N(item,"aid")==post.Aid)&&
            (Field(item,"bvid").ValueKind==JsonValueKind.Undefined||S(item,"bvid")==post.Bvid);
        bool linked=Consistent(data)&&(parts!=1||Consistent(part))&&
            (Field(arc,"season_id").ValueKind==JsonValueKind.Undefined||N(arc,"season_id")==0||N(arc,"season_id")==post.Collection);
        string? partCids=null;
        if(parts>1&&linked){
            linked=parts<=10000&&!AmbiguousField(data,"archive")&&!AmbiguousField(data,"videos")&&
                !new[]{"mid","aid","bvid"}.Any(key=>AmbiguousField(data,key))&&
                !new[]{"mid","aid","bvid","title","season_id","state","is_auditing","is_review"}.Any(key=>AmbiguousField(arc,key));
            var ids=new List<long>();
            var seen=new HashSet<long>();
            if(linked)foreach(var video in videos.EnumerateArray()){
                int index=ids.Count+1;
                if(video.ValueKind!=JsonValueKind.Object||!Consistent(video)||
                   new[]{"mid","aid","bvid","index","page","cid"}.Any(key=>AmbiguousField(video,key))||
                   Field(video,"index").ValueKind!=JsonValueKind.Undefined&&N(video,"index")!=index||
                   Field(video,"page").ValueKind!=JsonValueKind.Undefined&&N(video,"page")!=index||
                   N(video,"cid") is not long cid||cid is <=0 or >9007199254740991||!seen.Add(cid)){
                    linked=false;
                    break;
                }
                ids.Add(cid);
            }
            if(linked)partCids=JsonSerializer.Serialize(ids);
        }
        return new(uid,post.Aid,post.Bvid,post.Title,(int)state,description,reason,parts,N(arc,"duration")??N(part,"duration"),
            N(part,"cid"),(int?)N(arc,"tid"),ArchiveCopyright(arc).Code,editable,pending){
                Auditing=auditing,OwnerConfirmed=linked&&mid==uid,WebOrigin=WebOrigin(arc),
                PartCids=partCids,
                OwnerOmitted=linked&&Field(arc,"mid").ValueKind==JsonValueKind.Undefined};
    }

    internal async Task<NativeArchiveReadback> ReadOwnArchiveAsync(NativePost post,CancellationToken ct){
        if(Account is not {} user||user.Uid!=post.Uid||post.Aid<=0||post.Bvid.Length!=12||
           !post.Bvid.StartsWith("BV",StringComparison.Ordinal)||!post.Bvid.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("缺少本账号已核实的稿件编号。");
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid),ct);
        ct.ThrowIfCancellationRequested();
        if(!ReferenceEquals(Account,user))throw new InvalidDataException("读取单稿期间账号变化。");
        return ParseOwnArchive(data,user.Uid,post);
    }

    internal async Task<NativeArchiveReadback> ReadPendingArchiveAsync(NativePost post,NativeEditReceipt edit,CancellationToken ct){
        var owner=Account;
        var read=await ReadOwnArchiveAsync(post,ct);
        if(!read.OwnerOmitted||read.OwnerConfirmed||!read.PendingTargetsMatch(edit)||
           edit.Sent==default||edit.Sent>DateTimeOffset.UtcNow||
           owner==null||!ReferenceEquals(Account,owner)||ObservedDirectory is not {} snapshot)return read;
        // Never replace an explicit conflict with the current login. The one
        // extra read is useful only when the exact new CID has already appeared.
        bool SameDirectory()=>ReferenceEquals(Account,owner)&&ReferenceEquals(ObservedDirectory,snapshot)&&
            NativeRepairPlan.Complete(snapshot)&&snapshot.Videos.Any(v=>
                v.Aid==post.Aid&&v.Bvid==post.Bvid&&v.Title==post.Title)&&
            snapshot.Seasons.Any(s=>s.Id==post.Collection)&&
            !snapshot.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid));
        if(!SameDirectory())return read;
        var current=await Identity(ct);
        ct.ThrowIfCancellationRequested();
        return current.Uid==post.Uid&&SameDirectory()?read with{CorroboratedEdit=edit}:read;
    }
}
