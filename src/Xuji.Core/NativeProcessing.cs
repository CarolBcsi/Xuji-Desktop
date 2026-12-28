using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// These are observations only. No platform processing code or percentage is a
// receipt for an edit, an accepted submission or a published archive.
internal sealed record ProcessingPart(int Index,long Cid,int? State){
    public string Label=>ProcessingData.TranscodeLabel(State);
}
internal sealed record ProcessingAudit(int? State,int? Archive,int? Business){
    public string Label=>State switch{
        0=>"待审核",1=>"审核中",2=>"审核完成",3=>"已退回",4=>"已锁定",5=>"受限",_=>"审核状态未知"
    };
    public string ArchiveLabel=>Step(Archive);
    public string BusinessLabel=>Step(Business);
    static string Step(int? state)=>state switch{0=>"尚未开始",1=>"进行中",2=>"完成",_=>"未知"};
}
internal sealed record ProcessingResolution(string Format,string Status,int? Percent,bool Estimated,string? Failure){
    public string Label=>Status switch{
        "success"=>"已完成","processing"=>"转码中","failed"=>"失败","waiting"=>"等待中",_=>"未知"
    };
    public string ProgressText=>Percent is int n?(Estimated?"约 ":"")+n+"%":"—";
}
internal sealed record ProcessingDetail(long Cid,int? State,string? Failure,ProcessingResolution[] Resolutions){
    public string Label=>ProcessingData.TranscodeLabel(State);
}
internal sealed record ProcessingReport(long Aid,string Bvid,int ArchiveState,long? ArchiveCid,int Page,int Total,
    ProcessingPart[] Parts,ProcessingAudit? Audit,DateTimeOffset ObservedAt){
    public bool HasMore=>Page*ProcessingData.PageSize<Total;
    public bool Cached{get;init;}
    public ProcessingDetail? Detail{get;init;}
    public DateTimeOffset? DetailAt{get;init;}
    public bool DetailCached{get;init;}
    public string? DetailIssue{get;init;}
    public string? PendingEditObservation{get;init;}
}

public sealed partial class Store {
    internal NativeEditReceipt? ProcessingPending(long uid,DirectoryVideo target)=>ProcessingPending(uid,target,out _);
    internal NativeEditReceipt? ProcessingPending(long uid,DirectoryVideo target,out long? prior){
        prior=null;
        if(uid<=0||target.Aid<=0)return null;
        NativeEditReceipt? pending=null;
        if(MigrationTable("native_reviews")){
            using var cmd=Cmd("SELECT season,ep,record FROM native_reviews WHERE uid=$0 AND aid=$1",uid,target.Aid);
            using var row=cmd.ExecuteReader();
            if(row.Read()){
                var live=JsonSerializer.Deserialize<NativeReview>(row.GetString(2));
                if(live==null||live.Uid!=uid||live.Aid!=target.Aid||live.Bvid!=target.Bvid||
                   live.Title!=target.Title&&(live.PendingEdit==null||live.SubmittedTitle!=target.Title)||
                   live.Collection!=row.GetInt64(0)||live.Episode!=row.GetInt32(1))return null;
                pending=live.PendingEdit;
                // Early traffic edits only persisted BeforeCid on Edit. Keep
                // the exact receipt unchanged for concurrency comparisons.
                if(pending is {BeforeCid:null}&&live.Edit is {} edit&&
                   live.Digest==edit.FirstDigest&&CredibleReceipt(live,pending,DateTimeOffset.UtcNow))
                    prior=edit.BeforeCid;
            }
        }
        var early=HistoricalEdits(uid,false,target.Aid);
        if(early.Length!=0){
            prior=null;
            return pending==null&&early is [var item]&&item.Post.Bvid==target.Bvid&&
                item.Post.Title==target.Title?item.Receipt:null;
        }
        return pending is {Cid:>0}&&pending.Cid!=pending.BeforeCid&&pending.Sent!=default&&
            pending.Sent<=DateTimeOffset.UtcNow?pending:null;
    }

    internal static string DescribeProcessing(ProcessingReport report,NativeEditReceipt receipt,long? prior=null){
        if(report.Total!=1||report.Parts is not [var single])return "分 P 数量变化，原稿编辑结果仍待核实";
        if(single.Cid!=receipt.Cid)return single.Cid==(receipt.BeforeCid??prior)?
            "分 P 列表仍显示原视频，保留编辑回执":"分 P 列表未匹配目标视频，保留编辑回执";
        return "分 P 已匹配编辑目标 · "+(report.Detail?.Label??single.Label)+" · 仍需原稿回读确认";
    }
    internal bool RecordProcessingObservation(long uid,DirectoryVideo target,NativeEditReceipt receipt,ProcessingReport report)=>Atomic(()=>{
        if(report.Aid!=target.Aid||report.Bvid!=target.Bvid||ProcessingPending(uid,target,out var original)!=receipt)return false;
        string key=$"AID {target.Aid} · 待核 CID {receipt.Cid} · ";
        var message=key+DescribeProcessing(report,receipt,original)+" · "+(report.Audit?.Label??"审核状态未知");
        using var q=Cmd("SELECT detail FROM events WHERE kind='NATIVE_EDIT_PROCESSING' AND detail LIKE $0 ORDER BY id DESC LIMIT 1",key+"%");
        if(q.ExecuteScalar() is string prior&&prior==message)return false;
        Event("NATIVE_EDIT_PROCESSING",message);
        return true;
    });
}

internal static class ProcessingData {
    internal const int PageSize=20,MaxPage=500;
    internal const long MaxId=9_007_199_254_740_991;
    internal static string TranscodeLabel(int? state)=>state switch{
        0=>"待转码",1=>"转码中",2=>"转码完成",3=>"转码失败",_=>"转码状态未知"
    };
    static InvalidDataException Invalid()=>new("平台返回的稿件或分 P 数据不完整，未采用本次结果。");
    static JsonElement Field(JsonElement row,string name)=>
        row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var value)?value:default;
    static string Text(JsonElement row,string name)=>Field(row,name) is {ValueKind:JsonValueKind.String} value
        ?value.GetString()??"":"";
    static long? Number(JsonElement row,string name){
        var field=Field(row,name);
        if(field.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)return null;
        return field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out var n)?n:throw Invalid();
    }
    static int? Code(JsonElement row,string name)=>Number(row,name) switch{
        null=>null,>=int.MinValue and <=int.MaxValue and var n=>(int)n,_=>throw Invalid()
    };
    static double? Real(JsonElement row,string name)=>Field(row,name) is {ValueKind:JsonValueKind.Number} value&&
        value.TryGetDouble(out var n)&&double.IsFinite(n)&&n>=0?n:null;
    static void Identity(JsonElement node,DirectoryVideo target,long uid){
        if(node.ValueKind!=JsonValueKind.Object||
           Field(node,"aid").ValueKind!=JsonValueKind.Undefined&&Number(node,"aid")!=target.Aid||
           Field(node,"bvid").ValueKind!=JsonValueKind.Undefined&&Text(node,"bvid")!=target.Bvid||
           Field(node,"mid").ValueKind!=JsonValueKind.Undefined&&Number(node,"mid")!=uid)throw Invalid();
    }
    internal static (int State,long? Cid) Owner(JsonElement data,DirectoryVideo target,long uid){
        Identity(data,target,uid);
        var arc=Field(data,"archive");
        Identity(arc,target,uid);
        if(uid<=0||Number(arc,"aid")!=target.Aid||Text(arc,"bvid")!=target.Bvid||
           Text(arc,"title")!=target.Title||Number(arc,"mid")!=uid||Code(arc,"state") is not int state)
            throw Invalid();
        var items=Field(data,"videos");
        if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()!=1)return (state,null);
        Identity(items[0],target,uid);
        return (state,Number(items[0],"cid") is >0 and <=MaxId and var cid?cid:null);
    }
    internal static (int Total,ProcessingPart[] Rows) Parts(JsonElement data,DirectoryVideo target,long uid,int page){
        Identity(data,target,uid);
        var paging=Field(data,"page");
        var rows=Field(data,"videos");
        if(page is <1 or >MaxPage||Code(paging,"pn")!=page||Code(paging,"ps") is not (>=1 and <=PageSize)||
           Code(paging,"total") is not int total||total is <1 or >MaxPage*PageSize||
           rows.ValueKind!=JsonValueKind.Array)throw Invalid();
        int offset=(page-1)*PageSize;
        int count=rows.GetArrayLength();
        if(count==0||count!=Math.Min(PageSize,total-offset)||Code(paging,"ps")<count)throw Invalid();
        var result=new ProcessingPart[count];
        HashSet<long> cids=[];
        foreach(var row in rows.EnumerateArray()){
            Identity(row,target,uid);
            if(Number(row,"cid") is not long cid||cid is <=0 or >MaxId||!cids.Add(cid)||
               Code(row,"index") is not int index||index<=offset||index>offset+count||
               result[index-offset-1]!=null)throw Invalid();
            result[index-offset-1]=new(index,cid,Code(row,"xcode_state"));
        }
        return (total,result);
    }
    internal static ProcessingAudit Audit(JsonElement data,DirectoryVideo target,long uid){
        Identity(data,target,uid);
        var steps=Field(data,"audit_process");
        if(steps.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))throw Invalid();
        if(steps.ValueKind==JsonValueKind.Object)Identity(steps,target,uid);
        return new(Code(data,"aegis_state"),Code(steps,"archive_audit"),Code(steps,"business_audit"));
    }
    // Never return platform text, links, or identifiers hidden in error strings.
    static string? Failure(string reason){
        if(string.IsNullOrWhiteSpace(reason))return null;
        if(reason.Contains("编码")||reason.Contains("解码"))return "编解码异常";
        if(reason.Contains("音频")||reason.Contains("音轨"))return "音频异常";
        if(reason.Contains("格式")||reason.Contains("封装"))return "格式异常";
        if(reason.Contains("时长"))return "时长异常";
        if(reason.Contains("超时"))return "处理超时";
        return "平台报告异常";
    }
    static readonly Regex SafeFormat=new(@"^(?:[1-9][0-9]{2,3}[Pp](?:[0-9]{2,3}|[ +]?(?:HDR|流畅|标清|准高清|高清|高帧率|高码率|60帧))?|[1248][Kk](?:[ +]?(?:HDR|超高清))?|HDR(?:10)?|杜比视界|杜比音效|无损音质)\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static ProcessingResolution Resolution(JsonElement row){
        if(row.ValueKind!=JsonValueKind.Object)throw Invalid();
        var format=Text(row,"resolution").Trim();
        if(format.Length>24||!SafeFormat.IsMatch(format))format="其他清晰度";
        string status=Text(row,"status") switch{
            "failed"=>"failed","success"=>"success","processing"=>"processing","waiting"=>"waiting",_=>"unknown"
        };
        bool estimated=false;
        int? percent=status=="success"?100:null;
        if(status=="processing"){
            if(Real(row,"progress") is {} supplied&&supplied<=100)percent=Math.Min(99,(int)Math.Floor(supplied));
            else if(Real(row,"start_time") is {} start&&Real(row,"time_now") is {} now&&
                    Real(row,"estimated_time") is {} end&&now>=start&&end>start){
                percent=(int)Math.Clamp(Math.Round(100*((now-start)/(end-start))),0,99);
                estimated=true;
            }
        }
        return new(format,status,percent,estimated,status=="failed"?Failure(Text(row,"failure_reason")):null);
    }
    internal static ProcessingDetail Detail(JsonElement data,DirectoryVideo target,long uid,long cid){
        Identity(data,target,uid);
        if(cid is <=0 or >MaxId||Number(data,"cid")!=cid)throw Invalid();
        var list=Field(data,"transcode_list");
        int? state=Code(data,"xcode_state");
        var failure=state==3?Failure(Text(data,"fail_tip")):null;
        if(list.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return new(cid,state,failure,[]);
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>48)throw Invalid();
        return new(cid,state,failure,
            list.EnumerateArray().Select(Resolution).ToArray());
    }
}
