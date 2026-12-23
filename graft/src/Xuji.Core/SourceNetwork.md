# src/Xuji.Core/SourceNetwork.cs

- SourceNetwork · class · L5-L64 — internal sealed class SourceNetwork:HttpMessageHandler
- Setting · variable · L6-L6 — static string Setting=>Path.Combine(RuntimePaths.Data,"source-network.txt");
- Mode · variable · L7-L24 — internal static string Mode
- SourceNetwork · method · L27-L27 — internal SourceNetwork(bool catalog=false):this(Build(true,catalog),Build(false,catalog)){}
- SourceNetwork · method · L28-L30 — internal SourceNetwork(HttpMessageHandler proxy,HttpMessageHandler plain)
- Build · method · L31-L36 — static SocketsHttpHandler Build(bool proxy,bool catalog)=>new()
- SendAsync · method · L37-L62 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
- Dispose · method · L63-L63 — protected override void Dispose(bool disposing){if(disposing){system.Dispose();direct.Dispose();}base.Dispose(disposing);}
