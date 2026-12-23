# src/Xuji.Core/CatalogRequestPolicy.cs

- CatalogRequestPolicy · class · L7-L69 — internal sealed class CatalogRequestPolicy(TimeProvider clock)
- Query · class · L9-L9 — readonly record struct Query(Uri Url,string Profile,bool Json,string Referrer,string Mode);
- Delay · class · L11-L11 — readonly record struct Delay(int Failures,DateTimeOffset Until);
- Active · variable · L13-L13 — internal int Active=>running.Count;
- Service · method · L14-L14 — static string Service(Uri uri)=>uri.IdnHost is "api.xifanacg.com" or "next.xifanacg.com"?"xifanacg.com":uri.IdnHost;
- Remaining · method · L15-L18 — internal int Remaining(Uri url)
- Check · method · L19-L23 — internal void Check(Uri url)
- Failed · method · L24-L34 — internal void Failed(Uri url,TimeSpan? requested=null)
- Observe · method · L35-L45 — internal void Observe(Uri url,HttpResponseMessage response)
- Read · method · L46-L68 — internal async Task<string> Read(HttpRequestMessage request,bool json,string profile,
- CatalogTransport · class · L73-L88 — internal sealed class CatalogTransport(HttpMessageHandler inner,CatalogRequestPolicy policy):DelegatingHandler(inner)
- Policy · variable · L74-L74 — internal CatalogRequestPolicy Policy=>policy;
- SendAsync · method · L75-L87 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
- CatalogClient · class · L90-L92 — internal sealed class CatalogClient(HttpMessageHandler handler):HttpClient(handler)
- Policy · variable · L91-L91 — internal CatalogRequestPolicy? Policy{get;}=(handler as CatalogTransport)?.Policy;
