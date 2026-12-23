# src/Xuji.Core/OnlineSourceSearch.cs

- OnlineSourceResult · class · L8-L8 — public sealed record OnlineSourceResult(string Source,string Name,int Count,string Status,string ExactLink="");
- Store · class · L10-L294 — public sealed partial class Store
- SearchSpellings · method · L14-L28 — internal static string[] SearchSpellings(ShowRow row,BangumiEntry? entry,int season)
- FollowExactResult · method · L29-L46 — public SourceCandidate FollowExactResult(string show,int season,OnlineSourceResult result)=>Atomic(()=>
- PublicCatalogTransport · method · L49-L49 — internal static HttpMessageHandler PublicCatalogTransport()=>new CatalogTransport(new SourceNetwork(true),CatalogRequestPolicy.Shared);
- LookupAddress · method · L52-L59 — internal static Uri? LookupAddress(SourceProvider p,string query)
- WeekTitles · method · L61-L79 — static AnimeSearchHit[] WeekTitles(string html,string[] names,int season,int year)
- ReadLookupAsync · method · L81-L83 — internal static Task<string> ReadLookupAsync(HttpClient client,Uri url,bool json,CancellationToken token)=>
- ReadSearchAsync · method · L85-L89 — internal static Task<string> ReadSearchAsync(HttpClient client,AnimeProfile profile,string keyword,CancellationToken token)
- ReadDetailAsync · method · L91-L97 — internal static Task<string> ReadDetailAsync(HttpClient client,SourceCandidate hit,AnimeProfile? profile,CancellationToken token)
- BuildRequest · method · L99-L119 — static HttpRequestMessage BuildRequest(string method,Uri url,string body,string bodyType,
- SendLookupAsync · method · L121-L128 — static async Task<string> SendLookupAsync(HttpClient client,HttpRequestMessage request,bool json,CancellationToken token,AnimeProfile? profile=null)
- FetchLookupAsync · method · L129-L172 — static async Task<string> FetchLookupAsync(HttpClient client,HttpRequestMessage request,bool json,CancellationToken token,AnimeProfile? profile)
- ManualSearchPage · method · L174-L188 — internal Uri ManualSearchPage(string show,int season,string source)
- SearchOnlineAsync · method · L190-L191 — public Task<OnlineSourceResult[]> SearchOnlineAsync(string show,int season,IProgress<string>? progress=null,CancellationToken token=default)
- SearchOnlineCoreAsync · method · L193-L293 — internal async Task<OnlineSourceResult[]> SearchOnlineCoreAsync(string show,int season,HttpMessageHandler transport,
