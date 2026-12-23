using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xuji.Core;

public static class FeedRefreshTests {
    // This handler does not construct a transport or contact a DNS resolver.
    sealed class Fake(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>reply(request,token);
    }
    public static void Run(string temp,Action<bool,string> check)=>RunAsync(temp,check).GetAwaiter().GetResult();
    static async Task RunAsync(string temp,Action<bool,string> check){
        using var db=new Store(Path.Combine(temp,"feed-refresh-"+Guid.NewGuid().ToString("N")+".db"));
        db.UpsertLibraryShow("a1","测试番","测试番",[],"");
        const string rss="""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0"><channel><title>测试番</title><item><title>测试番 第3话</title>
            <enclosure url="https://media.example/3.mp4" type="video/mp4"/></item></channel></rss>
            """;
        const string endpoint="https://feed.example/series.xml";
        int calls=0;
        bool clean=false;
        static HttpResponseMessage Content(string body=rss){
            return new(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/rss+xml")};
        }
        Task<FeedReport> Read(Func<HttpResponseMessage>? response=null,string address=endpoint,bool authorized=true,
            CancellationToken token=default,bool stall=false){
            var fake=new Fake(async (m,ct)=>{
                calls++;
                clean=m.Method==HttpMethod.Get&&m.RequestUri?.AbsoluteUri==endpoint&&!m.Headers.Contains("Cookie")&&m.Headers.Authorization==null;
                if(stall)await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false);
                return response?.Invoke()??Content();
            });
            return db.RefreshFeedCore("monitor","a1",1,new Uri(address),authorized,fake,token,stall?TimeSpan.FromMilliseconds(60):null);
        }
        async Task<bool> Denied(Func<HttpResponseMessage>? response=null,string address=endpoint,bool authorized=true,
            CancellationToken token=default,bool stall=false){
            try{await Read(response,address,authorized,token,stall);return false;}
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or InvalidDataException or OperationCanceledException){return true;}
        }
        check(await Denied()&&calls==0,"订阅刷新：停机拒绝请求");
        db.StartDrill();
        check(await Denied()&&calls==0,"订阅刷新：未开启追踪不请求");
        db.SetPermission("a1","tracking",true);
        check(await Denied(authorized:false)&&await Denied(token:new CancellationToken(true))&&calls==0,"订阅刷新：未授权或预先取消不请求");
        db.SetScopePaused("preparation","",true);
        check(await Denied()&&calls==0,"订阅刷新：准备范围暂停不请求");
        db.SetScopePaused("preparation","",false);
        foreach(var address in new[]{"http://feed.example/a","https://127.0.0.1/a","https://[::1]/a","https://10.42.0.1/a",
            "https://portal.local/a","https://a@feed.example/a","https://feed.example:8080/a","https://feed.example/a?key=hidden"})
            if(!await Denied(address:address))throw new Exception("应在发送前拒绝无效订阅地址");
        check(calls==0,"订阅刷新：拒绝明文、私网、凭据和非标准端口");
        check(await Denied(()=>new HttpResponseMessage(HttpStatusCode.Redirect){Headers={Location=new Uri("https://other.example/")}})&&calls==1,
            "订阅刷新：拒绝重定向，不跟随");
        check((await Read(()=>new HttpResponseMessage(HttpStatusCode.TooManyRequests))).Status=="blocked"&&
            (await Read(()=>new HttpResponseMessage(HttpStatusCode.Unauthorized))).Status=="blocked","订阅刷新：限流及登录中断不重试");
        check(await Denied(()=>{var r=Content();r.Content.Headers.ContentLength=4194305;return r;})&&
            await Denied(()=>{var r=Content();r.Content.Headers.ContentLength=25;return r;})&&
            await Denied(()=>{var r=Content(new string('x',4194305));r.Content.Headers.ContentLength=null;return r;}),
            "订阅刷新：声明长度越界、截断、未知长度超限拒绝");
        check(await Denied(()=>{var r=Content();r.Content.Headers.ContentEncoding.Add("gzip");return r;})&&
            await Denied(()=>{var r=Content();r.Content.Headers.ContentType!.CharSet="GBK";return r;})&&
            await Denied(()=>Content(rss.Replace("UTF-8","ISO-8859-1")))&&
            await Denied(()=>new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent([255,254]){Headers={ContentType=new MediaTypeHeaderValue("application/xml")}}}),
            "订阅刷新：拒绝压缩、矛盾或损坏编码");
        check(await Denied(()=>Content("<html><body>请登录</body></html>"))&&
            await Denied(()=>Content("<!DOCTYPE rss><rss/>"))&&await Denied(stall:true),
            "订阅刷新：拒绝登录页、DTD 和等待超时");
        check(await Denied(()=>{db.Stop();db.StartDrill();return Content();})&&db.FeedObservations().Count==0,
            "订阅刷新：请求期间代次切换拒绝入库");
        var added=await Read();
        var duplicate=await Read();
        var show=db.Shows().Single();
        check(clean&&added.Added==1&&added.Entries.Single().Episode==3&&duplicate.Added==0&&db.FeedObservations().Count==1&&
            !show.Download&&!show.Upload&&db.Jobs().Count==0,"订阅刷新：授权无状态 GET、首见去重、不启下载和上传");
        Task<FeedReport> Detail(string body)=>db.RefreshFeedCore("detail","a1",1,new Uri("https://site.example/series/a1"),
            true,new Fake((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent(body,Encoding.UTF8,"text/html")})),detail:true);
        var visible=await Detail("<html><h1>测试番</h1><a href='/vodplay/a1-1-4.html'>第4集</a></html>");
        check(visible.Added==1&&visible.Entries.Single() is { Episode:4,Mp4:"" }&&
            (await Detail("<html>访问过于频繁</html>")).Status=="blocked"&&(await Detail(rss)).Status=="blocked"&&
            db.FeedObservations().Count==2,"详情读取：可见集号不授予下载，拒绝限流及伪装订阅");
        db.Stop();
    }
}
