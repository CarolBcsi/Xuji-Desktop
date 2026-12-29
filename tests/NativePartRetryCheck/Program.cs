using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text.Json;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("xuji-put-");
RuntimePaths.TestDirectory=root.FullName;
var file=Path.Combine(root.FullName,"offline.mp4");
var expected=new byte[2*Fixture.Block+131089];
new Random(42).NextBytes(expected);
var passed=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception("FAIL "+name);
    Console.WriteLine($"PASS {++passed} {name}");
}
try{
    await GatewayCases.Run(file,Check);
    File.WriteAllBytes(file,expected);
    var timed=new TaskCanceledException("HttpClient.Timeout",new TimeoutException());
    Check(NativePartRetry.PutInterrupted(timed)&&!NativePartRetry.Interrupted(timed)&&
        !NativePartRetry.PutInterrupted(new TimeoutException())&&!NativePartRetry.PutInterrupted(new TaskCanceledException()),
        "仅明确的 HttpClient 超时可重试同会话 PUT，不扩大预上传或普通取消的范围");
    foreach(var scenario in new[]{"tls","tls-zh","mid-write","lost","twice","exhausted","account","account-backoff","guard","cancel","cancel-backoff",
        "timeout","timeout-nested","timeout-exhausted","timeout-cancel","timeout-account","timeout-denied","timeout-login",
        "timeout-preupload","timeout-start","timeout-merge",
        "denied-on-retry","certificate-in-io",
        "certificate","unknown-tls","denied","proxy","quota","bad-source","truncated","preupload","start","merge",
        "401","403","407","408","412","429","500","502","503","504"}){
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var fixture=new Fixture(scenario,expected);
        using var creator=new NativeCreator(fixture,fixture);
        void SignIn()=>typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(99,"本地测试"));
        SignIn();
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,
            scenario is "truncated" or "bad-source"?FileShare.ReadWrite:FileShare.Read);
        bool paused=false;
        void Guard(){if(paused)throw new InvalidDataException("授权已变化");}
        fixture.Change=()=>{
            switch(scenario){
                case "timeout-account" or "account":SignIn();break; // Even a new authorization for the same uid is different.
                case "guard":paused=true;break;
                case "timeout-cancel" or "cancel":cts.Cancel();break;
                case "bad-source":File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-2));break;
                case "truncated":
                    using(var output=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
                        output.SetLength(Fixture.Block+17);
                    break;
            }
        };
        if(scenario=="cancel-backoff")fixture.Backoff=()=>cts.CancelAfter(25);
        if(scenario=="account-backoff")fixture.Backoff=SignIn;
        Exception? failure=null;
        string? filename=null;
        long cid=0;
        try{filename=await creator.Transfer(stream,Guard,fixture,cts.Token,transferredCid:x=>cid=x);}
        catch(Exception error){failure=error;}
        bool ok=scenario is "tls" or "tls-zh" or "mid-write" or "lost" or "twice" or "timeout" or "timeout-nested";
        bool exhausted=scenario is "exhausted" or "timeout-exhausted";
        bool ticket=scenario is "preupload" or "timeout-preupload",merge=scenario is "merge" or "timeout-merge";
        int retries=scenario=="twice"||exhausted?2:ok||scenario=="denied-on-retry"?1:0;
        int[] puts=ticket||scenario is "start" or "timeout-start"?[]:ok||merge?
            [1,..Enumerable.Repeat(2,retries+1),3]:[1,..Enumerable.Repeat(2,retries+1)];
        Check(fixture.Tickets==1&&fixture.Initialized==(ticket?0:1)&&fixture.Puts.SequenceEqual(puts)&&
            fixture.Merged==(ok||merge?1:0)&&fixture.Other==0&&stream.Position==0,
            scenario+" · 仅复用原任务同一分片，不重发初始化、合并、投稿或编辑");
        if(ok){
            Check(failure==null&&filename=="fixture"&&cid==73&&fixture.WaitForMerge&&fixture.Progress.Count==3+retries&&
                fixture.Progress.SequenceEqual(fixture.Progress.Order())&&fixture.Progress[^1]==expected.Length&&
                fixture.Progress.Count(p=>p==Fixture.Block)==1+retries&&fixture.Buffer is {Length:65536},
                scenario+" · 共用 64 KiB，按偏移重读，进度单调，合并清单无重复");
        }else{
            Check(failure!=null&&filename==null&&cid==0&&fixture.Progress.All(b=>b<expected.Length||merge),
                scenario+" · 未确认时不发布媒体编号或虚增进度");
            if(exhausted){
                string diagnostic=new CreatorFlowIssue("测试").Details(failure!);
                Check(failure is NativeTransferException {CanDefer:true,DiagnosticCode:"chunkInterrupted"}&&
                    diagnostic.Contains("第 2 分片")&&diagnostic.Contains("重试 2 次")&&!diagnostic.Contains("secret")&&
                    !diagnostic.Contains("bilivideo.com")&&!diagnostic.Contains(file)&&fixture.Progress.Count==3,
                    "退避上限与分片诊断，凭据、URL、路径不外泄");
            }
            if(scenario is "cancel" or "cancel-backoff" or "timeout-cancel")
                Check(failure is OperationCanceledException,"取消保持原语义并立即退出");
            if(scenario is "403" or "412" or "429" or "denied-on-retry")
                Check(NativeCreator.RequiresPause(failure!),"平台限制保留暂停语义");
            if(scenario=="truncated")File.WriteAllBytes(file,expected);
        }
    }
    using var sink=new Fixture("offline",expected);
    using var transport=new NativeCreatorTransport(new(),sink,sink);
    foreach(var route in new (IWebProxy?,int)[]{(new WebProxy(),0),(null,1)}){
        var attempt=new NativeCreatorTransport.UploadPart(2);
        attempt.CheckRoute(route);
        using var request=new HttpRequestMessage(HttpMethod.Put,"https://fixture.bilivideo.com/fixture");
        try{using var response=await transport.SendPartAsync(request,attempt,default);throw new Exception("未阻断切线");}
        catch(NativeTransferException error){
            Check(error.DiagnosticCode=="chunkRouteChanged"&&!error.CanDefer&&error.SafeReason.Contains("第 2 分片")&&
                sink.Other==0&&sink.Puts.Count==0,"线路或代理变化未发送旧分片");
        }
    }
    Console.WriteLine($"TOTAL {passed} checks passed");
}finally{File.Delete(file);root.Delete();}

sealed class Fixture(string scenario,byte[] expected):HttpMessageHandler,IProgress<NativeProgress> {
    internal const int Block=524288;
    internal int Tickets,Initialized,Merged,Other;
    internal readonly List<int> Puts=[];
    internal readonly List<long> Progress=[];
    internal bool WaitForMerge;
    internal byte[]? Buffer;
    internal Action? Change,Backoff;
    public void Report(NativeProgress value){
        if(value.Step is "正在向平台申请上传地址" or "已取得上传地址，正在建立传输"){
            if(Progress.Count!=0||value.Total!=0||value.Bytes!=0||value.ReusedBytes!=0)
                throw new Exception("建立传输前不可虚增进度或倒退");
            return;
        }
        if(value.Step.Contains("等待平台合并确认"))WaitForMerge=value.Total==value.Bytes&&value.Bytes>0&&Merged==0;
        Progress.Add(value.Bytes);
        if(value.Step.Contains("重试"))Backoff?.Invoke();
    }
    static HttpRequestException Tls(Exception? cause)=>new(HttpRequestError.SecureConnectionError,"TLS",cause);
    static HttpRequestException Lost()=>new(HttpRequestError.ResponseEnded,"secret https://fixture.bilivideo.com/");
    static TaskCanceledException Timed(Exception? cause=null)=>new("HttpClient.Timeout",new TimeoutException("timeout",cause));
    static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var uri=request.RequestUri!;
        if(request.Method==HttpMethod.Get&&uri.AbsolutePath=="/preupload"){
            Tickets++;
            if(scenario=="timeout-preupload")throw Timed();
            if(scenario=="preupload")throw Lost();
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://test/fixture.mp4",auth="secret",chunk_size=Block,biz_id=73});
        }
        if(uri.Host!="fixture.bilivideo.com"||request.Headers.GetValues("X-Upos-Auth").Single()!="secret"){
            Other++;throw new Exception("未授权请求");
        }
        if(request.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&output=json&")){
            Initialized++;
            if(scenario=="timeout-start")throw Timed();
            if(scenario=="start")throw Lost();
            return Json(new{upload_id="shared"});
        }
        if(request.Method==HttpMethod.Post){
            Merged++;
            using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var parts=body.RootElement.GetProperty("parts").EnumerateArray().ToArray();
            if(parts.Length!=3||parts.Where((p,i)=>p.GetProperty("partNumber").GetInt32()!=i+1||
                p.GetProperty("eTag").GetString()!="part"+(i+1)).Any())throw new Exception("合并清单不符");
            if(scenario=="timeout-merge")throw Timed();
            if(scenario=="merge")throw Lost();
            return Json(new{OK=1});
        }
        if(request.Method!=HttpMethod.Put){Other++;throw new Exception("非 PUT");}
        int number=int.Parse(uri.Query.Split("partNumber=")[1].Split('&')[0]);
        Puts.Add(number);
        int offset=(number-1)*Block;
        int length=Math.Min(expected.Length-offset,Block);
        if(uri.Query!=$"?uploadId=shared&partNumber={number}&chunk={number-1}&chunks=3&size={length}&start={offset}&end={offset+length}&total={expected.Length}"||
            request.Content!.Headers.ContentLength!=length)throw new Exception("同分片 URL 或长度发生变化");
        var attempt=Puts.Count(p=>p==2);
        if(number==2&&attempt==2&&scenario=="denied-on-retry")return new(HttpStatusCode.TooManyRequests){Content=new BrokenBody()};
        if(number==2&&attempt==1){
            Change?.Invoke();
            if(int.TryParse(scenario,out int status))return new((HttpStatusCode)status){Content=new BrokenBody()};
            switch(scenario){
                case "timeout-account" or "timeout-cancel":throw Timed();
                case "timeout-login":throw Timed(new TaskCanceledException("代理认证失败"));
                case "timeout-denied":throw Timed(new TaskCanceledException("canceled",
                    new HttpRequestException("denied",null,HttpStatusCode.Forbidden)));
                case "timeout-nested":throw Timed(new TaskCanceledException("canceled",
                    new IOException("transport",new SocketException((int)SocketError.OperationAborted))));
                case "tls" or "twice" or "denied-on-retry" or "account-backoff":
                    throw Tls(new IOException("Received an unexpected EOF or 0 bytes from the transport stream."));
                case "tls-zh":throw Tls(new IOException("无法从传输连接中读取数据。"));
                case "certificate":throw Tls(new AuthenticationException("certificate",new EndOfStreamException()));
                case "certificate-in-io":throw Tls(new IOException("TLS 证书校验期间 EOF。"));
                case "unknown-tls":throw Tls(null);
                case "denied":throw new HttpRequestException("denied",new EndOfStreamException(),HttpStatusCode.Forbidden);
                case "proxy":throw new HttpRequestException(HttpRequestError.ProxyTunnelError,"proxy",new EndOfStreamException());
                case "quota":throw Tls(new IOException("频率受限 EOF"));
            }
        }
        using var output=new Sink(this,expected,offset,number==2&&attempt==1&&scenario=="mid-write");
        await request.Content.CopyToAsync(output,ct);
        if(output.Written!=length)throw new Exception("分片未写完");
        if(number==2&&(scenario=="timeout-exhausted"||attempt==1&&scenario=="timeout"))throw Timed();
        if(number==2&&(scenario=="exhausted"||attempt==2&&scenario=="twice"||
            attempt==1&&scenario is "account" or "guard" or "cancel-backoff" or "bad-source" or "lost"))throw Lost();
        var reply=Json(new{});
        reply.Headers.ETag=new($"\"part{number}\"");
        return reply;
    }
    sealed class BrokenBody:HttpContent {
        protected override bool TryComputeLength(out long length){length=0;return false;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>throw Lost();
    }
    sealed class Sink(Fixture fixture,byte[] data,int offset,bool interrupt):MemoryStream {
        internal int Written;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken ct=default){
            ct.ThrowIfCancellationRequested();
            if(!MemoryMarshal.TryGetArray(bytes,out var segment)||!ReferenceEquals(fixture.Buffer??=segment.Array,segment.Array)||
                !bytes.Span.SequenceEqual(data.AsSpan(offset+Written,bytes.Length)))throw new Exception("分片偏移、内容或缓冲区变化");
            Written+=bytes.Length;
            if(interrupt&&Written==2*65536)throw new IOException("transport stream",new SocketException((int)SocketError.ConnectionReset));
            return ValueTask.CompletedTask;
        }
    }
}
