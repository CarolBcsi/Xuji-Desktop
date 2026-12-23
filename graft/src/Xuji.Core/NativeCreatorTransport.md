# src/Xuji.Core/NativeCreatorTransport.cs

- NativeCreator · class · L8-L10 — public sealed partial class NativeCreator
- LocalProxyRefused · method · L9-L9 — internal static bool LocalProxyRefused(Exception error)=>NativeCreatorTransport.LocalProxyRefused(error);
- NativeCreatorTransport · class · L14-L149 — internal sealed class NativeCreatorTransport:IDisposable
- Endpoint · struct · L15-L18 — internal readonly struct Endpoint(NativeCreatorTransport owner,bool site)
- SendAsync · method · L16-L17 — internal Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
- Site · variable · L19-L19 — internal Endpoint Site=>new(this,true);
- Storage · variable · L20-L20 — internal Endpoint Storage=>new(this,false);
- NativeCreatorTransport · method · L28-L33 — internal NativeCreatorTransport(CookieContainer jar,HttpMessageHandler? service=null,HttpMessageHandler? upload=null,
- Pool · class · L35-L57 — sealed class Pool:IDisposable
- Pool · method · L39-L55 — internal Pool(CookieContainer jar,(IWebProxy? Proxy,int Revision) route,
- Dispose · method · L56-L56 — public void Dispose(){Site.Dispose();Storage.Dispose();}
- SendAsync · method · L59-L90 — async Task<HttpResponseMessage> SendAsync(bool site,HttpRequestMessage request,CancellationToken ct)
- Dispose · method · L92-L101 — public void Dispose()
- Network · class · L105-L111 — static class Network
- Network · method · L107-L110 — static Network()
- ReadRoute · method · L112-L120 — static (IWebProxy Proxy,int Revision) ReadRoute()
- Connect · method · L123-L139 — static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct)
- LocalProxyRefused · method · L140-L148 — internal static bool LocalProxyRefused(Exception error)
