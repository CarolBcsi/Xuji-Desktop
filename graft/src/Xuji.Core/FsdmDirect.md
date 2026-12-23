# src/Xuji.Core/FsdmDirect.cs

- FsdmDirect · class · L7-L7 — public sealed record FsdmDirect(int Episode,int Line,int Slot,string Mp4);
- Store · class · L9-L159 — public sealed partial class Store
- ReadFsdmLookupAsync · method · L17-L25 — static async Task<string> ReadFsdmLookupAsync(HttpClient client,Uri page,CancellationToken token)
- CheckFsdmResponse · method · L29-L43 — static void CheckFsdmResponse(Uri page,string html)
- LegacyFsdmDetail · method · L45-L52 — Uri? LegacyFsdmDetail(string show)
- LegacyFsdmHits · method · L54-L63 — static AnimeSearchHit[] LegacyFsdmHits(string body,ShowRow row,Uri page,string[] names,int season,int year)
- RejectVerificationPage · method · L65-L69 — static void RejectVerificationPage(string html)
- FsdmPublicMp4 · method · L71-L105 — internal static string FsdmPublicMp4(string html,string title,int episode)
- ResolveFsdmDirectAsync · method · L107-L108 — public Task<FsdmDirect> ResolveFsdmDirectAsync(SourceCandidate hit,int line,int episode,bool authorized,CancellationToken token=default)
- ResolveFsdmCoreAsync · method · L110-L158 — internal async Task<FsdmDirect> ResolveFsdmCoreAsync(SourceCandidate hit,int line,int episode,bool authorized,
