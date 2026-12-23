using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Xuji.Core;

public static class FeedDownloadTests {
    sealed class Fixture(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken ct)=>Task.FromResult(send(message));
    }
    sealed class Tick(Action<long> action):IProgress<long> {public void Report(long value)=>action(value);}
    // The production transport is never instantiated in these tests. This
    // handler can reach only an ephemeral loopback listener, without TLS or DNS.
    sealed class Loopback(int port):HttpMessageHandler {
        readonly HttpMessageInvoker local=new(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false});
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken ct){
            using var req=new HttpRequestMessage(HttpMethod.Get,$"http://127.0.0.1:{port}/fixture.mp4");
            return await local.SendAsync(req,ct);
        }
        protected override void Dispose(bool disposing){if(disposing)local.Dispose();base.Dispose(disposing);}
    }
    public static void Run(string temp,Action<bool,string> check)=>RunAsync(temp,check).GetAwaiter().GetResult();
    static async Task RunAsync(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"feed-"+Guid.NewGuid().ToString("N"))).FullName;
        using var store=new Store(Path.Combine(home,"offline.db"));
        var id=store.EnsureMediaFixture();
        store.StartDrill();
        var content=new byte[320000];
        Encoding.ASCII.GetBytes("ftypisom").CopyTo(content,4);content[3]=24;
        var hash=Convert.ToHexString(SHA256.HashData(content));
        var first=new FeedDownloadRequest(id,1,1,new Uri("https://media.example.org/episode.mp4"),true,store.Control().Generation,hash,content.Length);
        var probeCount=0;
        Task<MediaInfo> Probe(string file,CancellationToken ct){
            ct.ThrowIfCancellationRequested();probeCount++;
            if(MediaEngine.Hash(file)!=hash)throw new Exception("fixture probe received unexpected bytes");
            return Task.FromResult(new MediaInfo(10,320,240,true,"synthetic"));
        }
        var calls=0;
        HttpResponseMessage Reply(int from=0,int? bytes=null,string tag="v1"){
            calls++;
            var response=new HttpResponseMessage(from==0?HttpStatusCode.OK:HttpStatusCode.PartialContent){
                Content=new ByteArrayContent(content,from,bytes??content.Length-from)
            };
            response.Headers.ETag=new EntityTagHeaderValue("\""+tag+"\"");
            response.Content.Headers.ContentLength=content.Length-from;
            response.Content.Headers.ContentType=new MediaTypeHeaderValue("video/mp4");
            if(from>0)response.Content.Headers.ContentRange=new ContentRangeHeaderValue(from,content.Length-1,content.Length);
            return response;
        }
        async Task<bool> Denied(FeedDownloadRequest r,Func<HttpRequestMessage,HttpResponseMessage>? response=null,
            CancellationToken ct=default,IProgress<long>? report=null,Func<string,CancellationToken,Task<MediaInfo>>? probe=null){
            try{
                await store.DownloadFeedCore(r,new Fixture(response??(_=>Reply())),probe??Probe,ct,report);
                return false;
            }catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException or OperationCanceledException){return true;}
        }
        check(await Denied(first with{Authorized=false})&&await Denied(first with{Generation=first.Generation+1})&&
            await Denied(first with{Show="other"})&&calls==0,"feed download explicit authorization, show and generation before transport");
        foreach(var invalid in new[]{"http://example.org/e.mp4","https://127.0.0.1/e.mp4","https://u@example.org/e.mp4",
             "https://media.example.org/e.mp4?x=1","https://media.example.org/e.html","https://media.example.org:444/e.mp4"})
            check(await Denied(first with{Url=new Uri(invalid)})&&calls==0,"feed download disallows non-public, credentialed or indirect URL");
        check(new[]{"127.0.0.1","10.1.1.1","192.168.1.1","100.64.0.1","169.254.1.1","172.16.0.1","::1","::ffff:127.0.0.1"}
            .All(x=>!Store.PublicFeedAddress(IPAddress.Parse(x))),"feed download address guard rejects nonpublic routes");
        store.SetPermission(id,"download",false);
        check(await Denied(first)&&calls==0,"feed download requires download permission");
        store.SetPermission(id,"download",true);store.SetScopePaused("preparation","",true);
        check(await Denied(first)&&calls==0,"feed download respects preparation pause");
        store.SetScopePaused("preparation","",false);
        check(await Denied(first,_=>Reply(bytes:12345))&&probeCount==0,"feed download truncated body retained as partial only");
        bool requested=false;
        check(await Denied(first,m=>{
            requested=m.Headers.Range?.Ranges.Single().From==12345&&m.Headers.IfRange?.EntityTag?.Tag=="\"v1\"";
            return Reply(12345,tag:"v2");
        })&&requested&&probeCount==0,"feed download Range and If-Range reject changed ETag");
        check(await Denied(first,_=>Reply(12346))&&await Denied(first,_=>Reply()),"feed download rejects wrong range or ignored range");
        var complete=await store.DownloadFeedCore(first,new Fixture(_=>Reply(12345)),Probe);
        check(complete.Resumed==12345&&complete.Bytes==content.Length&&complete.Sha256==hash&&MediaEngine.Hash(complete.Path)==hash,
            "feed download resumes verified prefix and publishes matching file");
        var before=calls;
        check(await Denied(first)&&calls==before&&MediaEngine.Hash(complete.Path)==hash,"feed download never replaces an existing destination");
        check(await Denied(first with{Episode=2},_=>new HttpResponseMessage(HttpStatusCode.Redirect)),"feed download rejects redirect");
        check(await Denied(first with{Episode=3,Length=50})&&await Denied(first with{Episode=4,Sha256=new string('0',64)})&&probeCount==1,
            "feed download length and digest gates precede probe");
        check(await Denied(first with{Episode=5},probe:(_,_)=>Task.FromResult(new MediaInfo(0,2,2,false,"invalid"))),
            "feed download failed media probe cannot publish");
        using var cancel=new CancellationTokenSource();
        check(await Denied(first with{Episode=6},ct:cancel.Token,report:new Tick(_=>cancel.Cancel()))&&cancel.IsCancellationRequested,
            "feed download cancellation during streaming");
        check(await Denied(first with{Episode=7},probe:(f,c)=>{store.Stop();return Probe(f,c);})&&
            Directory.GetFiles(home,"source.mp4",SearchOption.AllDirectories).Length==1,"feed download stop during probe fences publication");
        store.StartDrill();
        check(await Denied(first with{Episode=8}),"feed download stale generation after restart");
        var next=first with{Episode=8,Generation=store.Control().Generation};
        using var clock=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        async Task Serve(){
            using var socket=await listener.AcceptTcpClientAsync(clock.Token);
            await using var stream=socket.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            while(await reader.ReadLineAsync(clock.Token) is {Length:>0}){}
            Task Send(string line)=>stream.WriteAsync(Encoding.ASCII.GetBytes(line),clock.Token).AsTask();
            await Send("HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
            foreach(var chunk in content.Chunk(16384)){
                await Send(chunk.Length.ToString("X")+"\r\n");
                await stream.WriteAsync(chunk,clock.Token);await Send("\r\n");
            }
            await Send("0\r\n\r\n");
        }
        var server=Serve();
        var local=await store.DownloadFeedCore(next,new Loopback(((IPEndPoint)listener.LocalEndpoint).Port),Probe,clock.Token);
        await server;
        check(local.Bytes==content.Length&&MediaEngine.Hash(local.Path)==hash&&local.Resumed==0,"feed download real loopback HTTP chunked body reassembled");
    }
}
