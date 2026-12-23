# src/Xuji.Core/FeedPreparation.cs

- Store · class · L4-L81 — public sealed partial class Store
- InitFeedReceipts · method · L5-L8 — void InitFeedReceipts()=>Exec("""
- EpisodeKey · method · L9-L9 — static string EpisodeKey(FeedDownloadRequest request)=>FeedKey(new{request.Show,request.Season,request.Episode})[..32];
- AttachmentKey · method · L10-L10 — static string AttachmentKey(FeedDownloadRequest request)=>FeedKey(new{request.Url.AbsoluteUri,request.Sha256,request.Length})[..32];
- RefreshAndPrepare · method · L11-L29 — internal async Task<IReadOnlyList<long>> RefreshAndPrepare(string source,string show,int season,Uri feed,
- PrepareFeedEpisode · method · L30-L80 — internal async Task<long?> PrepareFeedEpisode(FeedReport report,DiscoveryEpisode gap,string tail,bool authorized,
