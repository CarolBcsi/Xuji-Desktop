using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    internal static bool LocalProxyRefused(Exception error)=>NativeCreatorTransport.LocalProxyRefused(error);
}

// Keep one cookie jar per account, but never share it with upload storage.
// A route change retires both pools. Only the caller decides whether to try a read again.
internal sealed class NativeCreatorTransport:IDisposable {
    internal readonly struct Endpoint(NativeCreatorTransport owner,bool site) {
        internal Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            owner.SendAsync(site,request,ct);
    }
    internal Endpoint Site=>new(this,true);
    internal Endpoint Storage=>new(this,false);
    // The first attempt binds this one PUT to the route actually selected
    // under the pool lock. A dropped connection can retire its pool without
    // invalidating that route. A proxy or network change cannot replay it.
    internal sealed class UploadPart(int number) {
        (IWebProxy? Proxy,int Revision)? first;
        internal void CheckRoute((IWebProxy? Proxy,int Revision) route){
            if(first is {} prior&&prior!=route)
                throw new NativeTransferException(NativeTransferFailure.ChunkRouteChanged,part:number);
            first??=route;
        }
    }
    internal Task<HttpResponseMessage> SendPartAsync(HttpRequestMessage request,UploadPart part,CancellationToken ct){
        if(request.Method!=HttpMethod.Put)throw new InvalidOperationException("仅上传分片允许使用此传输通道。");
        return SendAsync(false,request,ct,part);
    }
    readonly object gate=new();
    DateTimeOffset verifyAfter;
    long verificationCode;
    internal void WaitForVerification(DateTimeOffset until,long code){
        lock(gate)if(until>verifyAfter){verifyAfter=until;verificationCode=code;}
    }
    readonly SemaphoreSlim recoveringReads=new(1,1);
    long lastRecoveryRead;
    // Spread read-only account calls during the first recovery window. No
    // backlog for normal operation, storage transfers or final submissions.
    async Task PaceRecoveryRead(CancellationToken ct){
        lock(gate){
            if(verifyAfter==default)return;
            var now=DateTimeOffset.UtcNow;
            if(now<verifyAfter)throw NativeCreator.Verification(verificationCode,verifyAfter);
            if(now-verifyAfter>=TimeSpan.FromMinutes(20))return;
        }
        await recoveringReads.WaitAsync(ct).ConfigureAwait(false);
        try{
            lock(gate)if(DateTimeOffset.UtcNow<verifyAfter)throw NativeCreator.Verification(verificationCode,verifyAfter);
            if(lastRecoveryRead!=0){
                var wait=TimeSpan.FromMilliseconds(1250)-System.Diagnostics.Stopwatch.GetElapsedTime(lastRecoveryRead);
                if(wait>TimeSpan.Zero)await Task.Delay(wait,ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            lastRecoveryRead=System.Diagnostics.Stopwatch.GetTimestamp();
        }finally{recoveringReads.Release();}
    }
    readonly CookieContainer jar;
    readonly Func<(IWebProxy Proxy,int Revision)>? observe;
    readonly CancellationTokenSource shutdown=new();
    Pool? current;
    bool disposed;
    internal bool InjectedPeers {get;}

    internal NativeCreatorTransport(CookieContainer jar,HttpMessageHandler? service=null,HttpMessageHandler? upload=null,
        Func<(IWebProxy Proxy,int Revision)>? route=null){
        this.jar=jar;
        InjectedPeers=service!=null&&upload!=null;
        if(service==null&&upload==null)observe=route??ReadRoute;
        else current=new(jar,default,service,upload);
    }

    sealed class Pool:IDisposable {
        internal readonly (IWebProxy? Proxy,int Revision) Route;
        internal readonly HttpClient Site,Storage;
        internal int Users;
        internal Pool(CookieContainer jar,(IWebProxy? Proxy,int Revision) route,
            HttpMessageHandler? service=null,HttpMessageHandler? upload=null){
            Route=route;
            SocketsHttpHandler Handler(bool site){
                var handler=new SocketsHttpHandler{
                    AllowAutoRedirect=false,UseCookies=site,Proxy=route.Proxy,
                    AutomaticDecompression=site?DecompressionMethods.All:DecompressionMethods.None,
                    ConnectTimeout=TimeSpan.FromSeconds(12),PooledConnectionLifetime=TimeSpan.FromMinutes(2),
                    ConnectCallback=Connect
                };
                if(site)handler.CookieContainer=jar;
                return handler;
            }
            Site=new(service??Handler(true)){Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=16*1024*1024};
            var version=typeof(NativeCreatorTransport).Assembly.GetName().Version?.ToString(3)??"local";
            Site.DefaultRequestHeaders.UserAgent.ParseAdd($"XujiStudio/{version}");
            Storage=new(upload??Handler(false)){Timeout=TimeSpan.FromMinutes(3),MaxResponseContentBufferSize=1024*1024};
        }
        public void Dispose(){Site.Dispose();Storage.Dispose();}
    }

    async Task<HttpResponseMessage> SendAsync(bool site,HttpRequestMessage request,CancellationToken ct,UploadPart? part=null){
        ct.ThrowIfCancellationRequested();
        if(site&&request.Method==HttpMethod.Get&&request.RequestUri is {Host:"member.bilibili.com"} uri&&
           uri.AbsolutePath!="/preupload")await PaceRecoveryRead(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Pool active;
        CancellationTokenSource cancel;
        lock(gate){
            ObjectDisposedException.ThrowIf(disposed,this);
            if(verifyAfter>DateTimeOffset.UtcNow)throw NativeCreator.Verification(verificationCode,verifyAfter);
            if(observe!=null){
                var route=observe();
                if(current==null||current.Route!=route){
                    if(current is {Users:0})current.Dispose();
                    current=new(jar,route);
                }
            }
            active=current!;
            part?.CheckRoute(active.Route);
            active.Users++;
            cancel=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token,ct);
        }
        try{
            // A null content lets HTTP/1.1 retry after EOF even for the POST that
            // opens an upload. Explicit empty content keeps the same zero bytes on the wire.
            if(request.Method==HttpMethod.Post&&request.Content==null)request.Content=new ByteArrayContent([]);
            // A PUT consumes only the status and ETag. In particular, a broken
            // error response body must not turn an HTTP refusal into a retry.
            if(part!=null)return await active.Storage.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel.Token).ConfigureAwait(false);
            if(site&&request.Method==HttpMethod.Get&&request.RequestUri?.AbsolutePath=="/preupload"){
                // A truncated error body must not hide an explicit refusal
                // or its Retry-After and turn it into a connection retry.
                cancel.CancelAfter(active.Site.Timeout);
                var reply=await active.Site.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel.Token).ConfigureAwait(false);
                try{
                    if(reply.IsSuccessStatusCode)
                        await reply.Content.LoadIntoBufferAsync(active.Site.MaxResponseContentBufferSize,cancel.Token).ConfigureAwait(false);
                    return reply;
                }catch{reply.Dispose();throw;}
            }
            // Wait for the complete buffered response before releasing the pool.
            return await (site?active.Site:active.Storage).SendAsync(request,cancel.Token).ConfigureAwait(false);
        }catch(Exception e)when(observe!=null&&!cancel.IsCancellationRequested&&
            (e is HttpRequestException {StatusCode:null} or TaskCanceledException {InnerException:TimeoutException})){
            lock(gate)if(active==current)current=null;
            throw;
        }finally{
            cancel.Dispose();
            lock(gate)if(--active.Users==0&&active!=current)active.Dispose();
        }
    }

    public void Dispose(){
        lock(gate){
            if(disposed)return;
            disposed=true;
            if(current is {Users:0})current.Dispose();
            current=null;
        }
        shutdown.Cancel();
        shutdown.Dispose();
    }

    // .NET still chooses all proxies, bypasses and PAC rules. These hints only
    // invalidate sockets and never force a direct connection or override a proxy.
    static class Network {
        internal static int Revision;
        static Network(){
            try{NetworkChange.NetworkAddressChanged+=(_,_)=>Interlocked.Increment(ref Revision);}
            catch(Exception ex)when(ex is NetworkInformationException or PlatformNotSupportedException){}
        }
    }
    static (IWebProxy Proxy,int Revision) ReadRoute(){
        int revision=Volatile.Read(ref Network.Revision);
        if(OperatingSystem.IsWindows())try{
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
            if(key!=null)revision=HashCode.Combine(revision,key.GetValue("ProxyEnable"),key.GetValue("ProxyServer"),
                key.GetValue("ProxyOverride"),key.GetValue("AutoConfigURL"));
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return (HttpClient.DefaultProxy,revision);
    }

    static readonly object localProxyKey=new();
    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct){
        var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{
            await socket.ConnectAsync(context.DnsEndPoint,ct).ConfigureAwait(false);
            return new NetworkStream(socket,ownsSocket:true);
        }catch(Exception ex){
            socket.Dispose();
            // Only the handler's CONNECT to a verified loopback endpoint counts.
            // A direct socket refusal, text mentioning a proxy, and HTTP 407 do not.
            var request=context.InitialRequestMessage;
            if(!ct.IsCancellationRequested&&ex is SocketException {SocketErrorCode:SocketError.ConnectionRefused}&&
                request.Method==HttpMethod.Connect&&request.RequestUri is {IsLoopback:true} proxy&&
                proxy.IdnHost.Equals(context.DnsEndPoint.Host,StringComparison.OrdinalIgnoreCase)&&
                proxy.Port==context.DnsEndPoint.Port)ex.Data[localProxyKey]=true;
            throw;
        }
    }
    internal static bool LocalProxyRefused(Exception error){
        for(Exception? e=error;e!=null;e=e.InnerException){
            if(e is OperationCanceledException or HttpRequestException {StatusCode:not null} or
                HttpRequestException {HttpRequestError:not (HttpRequestError.ConnectionError or HttpRequestError.Unknown)}||
                NativeCreator.RequiresPause(e)||NativeCreator.NeedsLogin(e))return false;
            if(e is SocketException {SocketErrorCode:SocketError.ConnectionRefused}&&e.Data.Contains(localProxyKey))return true;
        }
        return false;
    }
}
