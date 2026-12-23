using System.Net;
using System.Net.Sockets;
using System.Text;
using Xuji.Core;

static void Check(bool value,string name){
    if(!value)throw new InvalidOperationException(name);
    Console.WriteLine("PASS "+name);
}

using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
var ct=limit.Token;
using var origin=new Loopback("origin",ct);
using var relay=new Loopback("proxy",ct);
var route=new LocalRoute(relay.Address);
int revision=0;
using var transport=new NativeCreatorTransport(new CookieContainer(),route:()=>(route,revision));
var site=transport.Site;
var storage=transport.Storage;
async Task<string> Send(NativeCreatorTransport.Endpoint client,string path="/",HttpMethod? method=null,CancellationToken? token=null){
    using var request=new HttpRequestMessage(method??HttpMethod.Get,new Uri(origin.Address,path));
    if(path=="/body-drop")request.Content=new StringContent("data");
    using var reply=await client.SendAsync(request,token??ct);
    return await reply.Content.ReadAsStringAsync(ct);
}
var first=await Send(site);
Check(first=="proxy-1"&&await Send(site)==first&&origin.Requests==0,"unchanged route reuses its connection");
Check(await Send(storage)=="proxy-2","upload has a separate pool");
foreach(var (path,method) in new[]{("/drop",HttpMethod.Post),("/body-drop",HttpMethod.Post),("/body-drop",HttpMethod.Put)}){
    int before=relay.Requests;
    try{await Send(storage,path,method);throw new Exception("missing failure");}
    catch(HttpRequestException){}
    Check(relay.Requests==before+1,$"interrupted storage {method} {path} was sent only once (observed {relay.Requests-before})");
    var next=await Send(site);
    Check(next!=first,"after a failed upload the next site request uses a fresh connection");
    first=next;
}
revision++;
Check(await Send(site)!=first,"network change invalidates old sockets even when the proxy address is unchanged");
await Send(site,"/seed");
route=new LocalRoute(null);
Check(await Send(site)=="origin-1"&&await Send(storage)=="origin-2","both clients follow the new proxy choice without a restart");
Check(await Send(site,"/cookie")=="present"&&await Send(storage,"/cookie")=="absent",
    "site keeps its synthetic cookie across switches and storage never gets it");
var pause=origin.PauseNext();
var old=Send(storage);
await pause.Ready.Task.WaitAsync(ct);
route=new LocalRoute(relay.Address);
var fresh=await Send(site);
Check(fresh.StartsWith("proxy-")&&!old.IsCompleted,"new route is usable while a previous response is being read");
pause.Release.SetResult();
Check(await old=="origin-2"&&await Send(site)==fresh,"retiring a pool leaves unfinished responses intact");
using(var cancel=new CancellationTokenSource()){
    int before=relay.Requests;
    pause=relay.PauseNext();
    var polling=Send(storage,token:cancel.Token);
    await pause.Ready.Task.WaitAsync(ct);
    cancel.Cancel();
    try{await polling;throw new Exception("cancelled request unexpectedly completed");}
    catch(OperationCanceledException){}
    pause.Release.SetResult();
    Check(relay.Requests==before+1&&await Send(site)==fresh,"caller cancellation neither replays nor replaces the other connection");
    before=relay.Requests;
    try{await Send(storage,token:cancel.Token);throw new Exception("cancelled before send");}
    catch(OperationCanceledException){}
    Check(relay.Requests==before,"a pre-cancelled request sends no bytes");
}

// Reserve a loopback port without listening. This makes a real refused TCP
// connection possible without contacting the system proxy or any remote site.
using var idle=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
idle.Bind(new IPEndPoint(IPAddress.Loopback,0));
var closed=new Uri($"http://127.0.0.1:{((IPEndPoint)idle.LocalEndPoint!).Port}/");
async Task<HttpRequestException> Failure(Uri target){
    using var req=new HttpRequestMessage(HttpMethod.Get,target);
    try{using var res=await site.SendAsync(req,ct);}
    catch(HttpRequestException ex){return ex;}
    throw new InvalidOperationException("expected failure");
}
var secure=new UriBuilder(origin.Address){Scheme="https"}.Uri;
var challenge=await Failure(secure);
Check(challenge.StatusCode==HttpStatusCode.ProxyAuthenticationRequired&&!NativeCreator.LocalProxyRefused(challenge),
    "proxy authentication is not a socket refusal");
route=new LocalRoute(null);
var direct=await Failure(closed);
Check(WatchNetworkRecovery.ConnectionRefused(direct)&&!NativeCreator.LocalProxyRefused(direct),
    "even a direct loopback socket refusal is not marked as a proxy failure");
route=new LocalRoute(closed);
var refused=await Failure(secure);
Check(WatchNetworkRecovery.ConnectionRefused(refused)&&NativeCreator.LocalProxyRefused(refused)&&!CreatorReadRecovery.Temporary(refused),
    "a refused loopback CONNECT has a private marker and does not trigger ordinary retries");
try{
    await CreatorDirectory.ReadAsync((_,_,_,_)=>Task.FromException<string>(refused),token:ct);
    throw new Exception("expected directory error");
}catch(InvalidDataException ex){
    Check(NativeCreator.LocalProxyRefused(ex),"directory error preserves local proxy evidence");
}
Check(!NativeCreator.LocalProxyRefused(new HttpRequestException(HttpRequestError.ConnectionError,
    "proxy 127.0.0.1 refused",new SocketException((int)SocketError.ConnectionRefused))),
    "text and socket code alone cannot attribute a refusal to a proxy");
Check(!NativeCreator.LocalProxyRefused(new TaskCanceledException("stop",refused))&&
      !NativeCreator.LocalProxyRefused(new HttpRequestException(HttpRequestError.UserAuthenticationError,"login",refused))&&
      !NativeCreator.LocalProxyRefused(new HttpRequestException("refused",refused,HttpStatusCode.Forbidden)),
    "cancellation, authentication and HTTP responses take precedence");
route=new LocalRoute(null);
Check((await Send(site)).StartsWith("origin-")&&await Send(site,"/cookie")=="present",
    "same client recovers after proxy shutdown with its existing site cookie");
pause=origin.PauseNext();
old=Send(site);
await pause.Ready.Task.WaitAsync(ct);
revision++;
await Send(storage);
transport.Dispose();
try{await old;throw new Exception("closing did not stop a pending read");}
catch(OperationCanceledException){Check(true,"closing also cancels requests on a retired pool");}
pause.Release.SetResult();
try{await Send(site);throw new Exception("closed transport was reused");}
catch(ObjectDisposedException){Check(true,"closed account cannot create another pool");}

sealed class LocalRoute(Uri? proxy):IWebProxy {
    public ICredentials? Credentials{get;set;}
    public Uri? GetProxy(Uri destination)=>proxy;
    public bool IsBypassed(Uri host)=>proxy==null;
}

sealed class Loopback:IDisposable {
    readonly TcpListener server=new(IPAddress.Loopback,0);
    readonly CancellationTokenSource stop;
    readonly string name;
    int connections,requests;
    internal int Requests=>Volatile.Read(ref requests);
    internal Uri Address{get;}
    internal sealed class Pause {
        internal readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    Pause? pending;
    internal Pause PauseNext(){
        var pause=new Pause();
        Volatile.Write(ref pending,pause);
        return pause;
    }
    internal Loopback(string name,CancellationToken ct){
        this.name=name;
        stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        server.Start();
        Address=new($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/");
        _=Run(stop.Token);
    }
    async Task Run(CancellationToken ct){
        try{
            while(true){
                var client=await server.AcceptTcpClientAsync(ct);
                _=Serve(client,++connections,ct);
            }
        }catch(Exception)when(ct.IsCancellationRequested){}
    }
    async Task Serve(TcpClient client,int id,CancellationToken ct){
        using(client)try{
            var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII);
            while(await reader.ReadLineAsync(ct) is {} line){
                bool cookie=false;
                while(await reader.ReadLineAsync(ct) is {Length:>0} header)
                    if(header.StartsWith("Cookie:",StringComparison.OrdinalIgnoreCase)&&header.Contains("probe=yes"))cookie=true;
                Interlocked.Increment(ref requests);
                if(line.StartsWith("CONNECT ")){
                    await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\n\r\n"u8.ToArray(),ct);
                    return;
                }
                if(line.Contains("/body-drop ")){
                    await reader.ReadBlockAsync(new char[4],ct);
                    return;
                }
                if(line.Contains("/drop "))return;
                string body=line.Contains("/cookie ")?(cookie?"present":"absent"):$"{name}-{id}";
                string seed=line.Contains("/seed ")?"Set-Cookie: probe=yes; Path=/\r\n":"";
                var response=$"HTTP/1.1 200 OK\r\n{seed}Content-Length: {body.Length}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response),ct);
                if(Interlocked.Exchange(ref pending,null) is {} pause){
                    pause.Ready.TrySetResult();
                    await pause.Release.Task.WaitAsync(ct);
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes(body),ct);
            }
        }catch(IOException){}catch(Exception)when(ct.IsCancellationRequested){}
    }
    public void Dispose(){
        stop.Cancel();
        server.Stop();
        stop.Dispose();
    }
}
