# src/Xuji.Core/OnlineEpisodeDetail.cs

- Store · class · L7-L255 — public sealed partial class Store
- UsesBangumiCatalog · method · L8-L8 — internal static bool UsesBangumiCatalog(string provider)=>provider is "次元城" or "milimili";
- PublicDetail · method · L11-L39 — internal static (Uri Url,string Work) PublicDetail(SourceCandidate hit)
- DetailNumber · method · L43-L48 — static int DetailNumber(string label)
- ReadPublicEpisodes · method · L49-L54 — internal static EpisodePack ReadPublicEpisodes(SourceCandidate hit,string html,
- ReadGiriEpisodes · method · L56-L73 — static EpisodePack ReadGiriEpisodes(SourceCandidate hit,string body)
- ParsePublicDetail · method · L77-L138 — static EpisodePack ParsePublicDetail(SourceCandidate hit,string html,
- ReadAgeEpisodes · method · L140-L152 — static EpisodePack ReadAgeEpisodes(SourceCandidate hit,string html)
- RefreshOnlineEpisodesAsync · method · L154-L161 — public async Task<FeedReport> RefreshOnlineEpisodesAsync(SourceCandidate hit,bool authorized,CancellationToken token=default)
- RefreshOnlineEpisodesCoreAsync · method · L163-L234 — internal async Task<FeedReport> RefreshOnlineEpisodesCoreAsync(SourceCandidate hit,bool authorized,
- ChooseWatchLine · method · L236-L243 — EpisodeLine ChooseWatchLine(SourceCandidate hit,EpisodePack pack,EditionRule rule)
- ChoosePublicLine · method · L244-L254 — internal static EpisodeLine ChoosePublicLine(EpisodePack pack,EditionRule rule)
