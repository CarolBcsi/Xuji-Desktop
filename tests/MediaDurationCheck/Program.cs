using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xuji.Core;

RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-duration-").FullName;
static void Check(bool value,string name){
    if(!value)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
static HttpResponseMessage Reply(HttpStatusCode code,string body="")=>new(code){Content=new StringContent(body)};
const string vod="#EXTM3U\n#EXTINF:10.125,\na.ts\n#EXTINF:20,\nb.ts\n#EXT-X-ENDLIST\n";
const string master="#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=12\nlo.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=65\nhi.m3u8\n";
var page=new Uri("https://player.example.org/a/1");
var media=new PlayMedia(new Uri("https://media.example.org/a/master.m3u8?private=hide"),"GET",Page:page);
var embedded=media with{Body="\uFEFF"+vod,Method="POST"};
static HttpMessageHandler Never()=>throw new Exception("unexpected network");
Check(await MediaDurationProbe.GetAsync(embedded,transport:Never)==30.125,"POST 正文直接求和，零请求");
Check(await MediaDurationProbe.GetAsync(embedded with{Body=null},transport:Never)==null,"不重放 POST");
foreach(var invalid in new[]{vod.Replace("#EXT-X-ENDLIST",""),vod.Replace("10.125","NaN"),vod.Replace("a.ts","b.ts"),
    vod.Replace("a.ts","http://127.0.0.1/x.ts"),vod.Replace("#EXTM3U","#EXTM3U\n#EXT-X-KEY:METHOD=AES-128")})
    Check(await MediaDurationProbe.GetAsync(embedded with{Body=invalid},transport:Never)==null,"拒绝非完整、非法或加密清单");
var list=new Stub((r,n)=>{
    Check(r.Headers.Referrer==page&&r.Headers.Range==null,"清单保留原播放页，不附带 Range");
    if(n==1){
        var redirect=Reply(HttpStatusCode.Found);
        redirect.Headers.Location=new("https://cdn.example.org/moved/start.m3u8");
        return redirect;
    }
    if(n==2)return Reply(HttpStatusCode.OK,master);
    Check(n==3&&r.RequestUri!.AbsoluteUri=="https://cdn.example.org/moved/hi.m3u8","跨域重定向后的相对高带宽子清单");
    return Reply(HttpStatusCode.OK,vod);
});
Check(await MediaDurationProbe.GetAsync(media,transport:()=>list)==30.125&&list.Calls==3,"只取主子清单，无分片请求");
var child=new Stub((r,n)=>Reply(HttpStatusCode.OK,vod));
Check(await MediaDurationProbe.GetAsync(embedded with{Body=master},transport:()=>child)==30.125&&child.Calls==1,"已捕获主清单只取一次子清单");
var nested=new Stub((r,n)=>Reply(HttpStatusCode.OK,master));
Check(await MediaDurationProbe.GetAsync(media,transport:()=>nested)==null&&nested.Calls==2,"多级清单与下载器一致拒绝");
var limited=new Stub((r,n)=>{
    var x=Reply(HttpStatusCode.TooManyRequests);x.Headers.RetryAfter=new(TimeSpan.FromSeconds(70));return x;
});
try{await MediaDurationProbe.GetAsync(media,transport:()=>limited);throw new Exception("missing rate limit");}
catch(PlayRateLimitedException ex){Check(limited.Calls==1&&ex.RetryAfter.TotalSeconds==70,"限流不重试，保留 Retry-After");}
var clock=DateTimeOffset.FromUnixTimeSeconds(1800000000);
Check(PlayRateLimitedException.FromHeader(429,"10000",clock).RetryAfter.TotalSeconds==10000&&
    PlayRateLimitedException.FromHeader(429,clock.AddHours(2).ToString("R"),clock).RetryAfter.TotalSeconds==7200&&
    PlayerPageLink.StopForHttp(429,7200) is PlayRateLimitedException{RetryAfter.TotalSeconds:7200},
    "限流等待支持秒数和 HTTP 日期，超过一小时不截短");
Check(PlayRateLimitedException.FromHeader(429,"broken",clock).Message.Contains("未提供")&&
    PlayRateLimitedException.FromHeader(429,null,clock).RetryAfter==TimeSpan.Zero&&
    !PlayRateLimitedException.FromHeader(503,"120",clock).Message.Contains("429"),
    "缺少限流头不虚构秒数，503 不误报为 429");
foreach(var code in new[]{HttpStatusCode.Forbidden,HttpStatusCode.OK}){
    var guarded=new Stub((r,n)=>Reply(code,"<html>verification</html>"));
    try{await MediaDurationProbe.GetAsync(media,transport:()=>guarded);throw new Exception("missing refusal");}
    catch(InvalidDataException e){Check(guarded.Calls==1&&e.Message.Contains("验证")&&!e.Message.Contains("hide"),"拒绝及验证页停止，不泄漏地址");}
}
var blocked=new Uri("https://www.880nnn.com/play/20340-3-1/");
foreach(var m in new[]{embedded with{Page=blocked},media with{Url=blocked}}){
    try{await MediaDurationProbe.GetAsync(m,transport:Never);throw new Exception("blocked");}
    catch(InvalidDataException e){Check(e.Message.Contains("黑名单"),"页面或媒体黑名单请求前停止");}
}
var redirectBlocked=new Stub((r,n)=>{
    var x=Reply(HttpStatusCode.Found);x.Headers.Location=blocked;return x;
});
try{await MediaDurationProbe.GetAsync(media,transport:()=>redirectBlocked);throw new Exception("blocked redirect");}
catch(InvalidDataException e){Check(redirectBlocked.Calls==1&&e.Message.Contains("黑名单"),"跳转目标同样拦截");}
try{await MediaDurationProbe.GetAsync(embedded,new CancellationToken(true),Never);throw new Exception("cancel");}
catch(OperationCanceledException){Check(true,"调用方取消直接传递");}

static byte[] Atom(string type,byte[] payload){
    byte[] data=new byte[payload.Length+8];BinaryPrimitives.WriteUInt32BigEndian(data,(uint)data.Length);
    Encoding.ASCII.GetBytes(type).CopyTo(data,4);payload.CopyTo(data,8);return data;
}
static byte[] Movie(bool tail,bool v1,uint scale=1000){
    byte[] mvhd=new byte[v1?112:100];mvhd[0]=(byte)(v1?1:0);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(v1?20:12),scale);
    if(v1)BinaryPrimitives.WriteUInt64BigEndian(mvhd.AsSpan(24),1430125);
    else BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16),1430125);
    var movie=Atom("moov",Atom("mvhd",mvhd));
    var data=Atom("mdat",new byte[200000]);
    var type=Atom("ftyp","isom0000"u8.ToArray());
    return tail?[..type,..data,..movie]:[..type,..movie,..data];
}
static Stub Ranges(byte[] file,bool mismatch=false)=>new((r,n)=>{
    var range=r.Headers.Range!.Ranges.Single();
    long start=range.From!.Value,end=Math.Min(range.To!.Value,file.Length-1);
    if(end-start+1>65536||n>2||n==2&&start!=200024)throw new Exception("oversized probe");
    var result=new HttpResponseMessage(HttpStatusCode.PartialContent){
        Content=new ByteArrayContent(file,(int)start,(int)(end-start+1))
    };
    result.Content.Headers.ContentRange=new ContentRangeHeaderValue(start,end,file.Length);
    result.Headers.ETag=new EntityTagHeaderValue(mismatch&&n==2?"\"v2\"":"\"v1\"");
    if(n==2&&r.Headers.IfRange==null)throw new Exception("missing validator");
    return result;
});
var mp4=media with{Url=new Uri("https://media.example.org/file.mp4")};
var fileBytes=Movie(true,false);
var opaque=media with{Url=new Uri("https://media.example.org/playback"),RangedMp4Bytes=fileBytes.Length};
var player=opaque with{RangedMp4Bytes=426577527};
const string observation="""[{"src":"https://media.example.org/intro","seconds":12},{"src":"https://media.example.org/playback","seconds":1420.085}]""";
var timed=PlayerPageLink.WithTiming(player,["null",observation]);
Check(await MediaDurationProbe.GetAsync(timed,transport:Never)==1420.085,"已确认的同一视频使用播放器时长，不再发时长请求");
Check(PlayerPageLink.WithTiming(player with{RangedMp4Bytes=null},[observation]).PlayerSeconds==null&&
    PlayerPageLink.WithTiming(player with{Method="POST"},[observation]).PlayerSeconds==null&&
    PlayerPageLink.WithTiming(player with{Url=new Uri("https://media.example.org/playback?c=1")},[observation]).PlayerSeconds==null,
    "无 206 证明、非 GET 和不同资源不能借用媒体时长");
Check(PlayerPageLink.WithTiming(player,[observation,observation.Replace("1420.085","1428")]).PlayerSeconds==null&&
    PlayerPageLink.WithTiming(player,[observation.Replace("1420.085","-1"),"{"]).PlayerSeconds==null,"冲突或错误的页面时长不参与比对");
var opaqueServer=Ranges(fileBytes);
Check(await MediaDurationProbe.GetAsync(opaque,transport:()=>opaqueServer)==1430.125&&opaqueServer.Calls==2,
    "播放器已证实的无扩展名 MP4 以两个 64 KiB 范围读取时长");
var changedServer=Ranges(fileBytes);
Check(await MediaDurationProbe.GetAsync(opaque with{RangedMp4Bytes=fileBytes.Length+1},transport:()=>changedServer)==null&&changedServer.Calls==1,
    "点播资源长度变化不采信元数据");
foreach(var tail in new[]{false,true})foreach(var v1 in new[]{false,true}){
    var server=Ranges(Movie(tail,v1));
    Check(await MediaDurationProbe.GetAsync(mp4,transport:()=>server)==1430.125&&server.Calls==(tail?2:1),
        $"MP4 {(tail?"尾部":"首部")} moov，mvhd {(v1?"v1":"v0")}，最多两次 64 KiB Range");
}
var ignored=new Stub((r,n)=>new(HttpStatusCode.OK){Content=new NoRead()});
Check(await MediaDurationProbe.GetAsync(mp4,transport:()=>ignored)==null&&ignored.Calls==1,"忽略 Range 时不读完整响应");
Check(await MediaDurationProbe.GetAsync(mp4,transport:()=>Ranges(Movie(true,false),true))==null,"跨 Range 内容变化拒绝");
Check(await MediaDurationProbe.GetAsync(mp4,transport:()=>Ranges(Movie(false,false,0)))==null,"非法时间基拒绝");

sealed class Stub(Func<HttpRequestMessage,int,HttpResponseMessage> respond):HttpMessageHandler {
    internal int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(request.Method!=HttpMethod.Get||request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))
            throw new Exception("nonpublic request");
        var response=respond(request,++Calls);
        response.RequestMessage=request;
        return Task.FromResult(response);
    }
}
sealed class NoRead:HttpContent {
    protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>throw new Exception("should not buffer");
    protected override bool TryComputeLength(out long length){length=0;return false;}
}
