using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Web;

sealed class FakeTime:TimeProvider{
    int offset;
    public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UtcNow.AddSeconds(offset);
    internal void Advance(int seconds)=>offset+=seconds;
}

sealed class Fake:HttpMessageHandler {
    internal const string Bv="BV1XX1XX1XXX",Title="星港 · 第 8 话";
    internal const long Aid=112233,Uid=811;
    internal long Owner=Uid;
    internal long? WrongCid;
    internal int Total=21,AuditCode,Status=200;
    internal bool Sent;
    internal Func<CancellationToken,Task>? During;
    internal Func<CancellationToken,Task>? DuringParts;
    internal readonly List<string> Reads=[];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get||request.RequestUri is not {Scheme:"https",Host:"member.bilibili.com"} url||
           request.Headers.Referrer?.AbsoluteUri!="https://member.bilibili.com/"&&
           !(url.AbsolutePath=="/x/vupre/web/archive/view"&&request.Headers.Referrer==null))
            throw new Exception("不允许改换接口、执行写入或读取其他资源");
        var args=HttpUtility.ParseQueryString(url.Query);
        if(args["bvid"]!=Bv||args["aid"]!=null)throw new Exception("仅允许使用当前稿件编号");
        var route=url.AbsolutePath;
        lock(Reads)Reads.Add(route);
        int number=int.Parse(args["pn"]??"1");
        int offset=(number-1)*20;
        if(route.EndsWith("videos")&&(args["ps"]!="20"||args["mode"]!="0"))throw new Exception("分页参数不符");
        if(During!=null&&!Sent){Sent=true;await During(ct);}
        if(DuringParts!=null&&route.EndsWith("videos"))await DuringParts(ct);
        object data=route switch{
           "/x/vupre/web/archive/view"=>new{archive=new{mid=Owner,aid=Aid,bvid=Bv,title=Title,state=-60},
                videos=new[]{new{cid=800}}},
           "/x/web/detail/videos"=>new{page=new{total=Total,pn=number,ps=Math.Max(1,Math.Min(20,Total-offset))},
                videos=Enumerable.Range(offset+1,Math.Max(0,Math.Min(20,Total-offset))).Reverse().Select(i=>
                    new{index=i,cid=800L+i,xcode_state=i==1?1:2})},
           "/x/web/detail/audit"=>new{aegis_state=1,audit_process=new{archive_audit=2,business_audit=1}},
           "/x/web/detail/xcode"=>new{cid=WrongCid??long.Parse(args["cid"]!),xcode_state=1,xcode_tip="token SENSITIVE",
                fail_tip="https://private.example.org/session",transcode_list=new object[]{
                    new{resolution="360P 流畅",status="success"},
                    new{resolution="720P 准高清",status="processing",progress=52},
                    new{resolution="1080P 60帧",status="processing",start_time=100,time_now=133,estimated_time=200},
                    new{resolution="4K 超高清",status="failed",failure_reason="编码失败 https://secret.example.org/SENSITIVE"},
                    new{resolution="SENSITIVE",status="unknown/SENSITIVE"}
                }},
           _=>throw new Exception("不允许在模拟读取中扫描、登录、改稿或发送媒体")
        };
        var result=new HttpResponseMessage((HttpStatusCode)Status){RequestMessage=request,Content=new StringContent(
            JsonSerializer.Serialize(new{code=route.EndsWith("audit")?AuditCode:0,data}),Encoding.UTF8,"application/json")};
        if(Status==429)result.Headers.RetryAfter=new(TimeSpan.FromHours(2));
        return result;
    }
}
