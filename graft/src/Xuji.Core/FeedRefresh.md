# src/Xuji.Core/FeedRefresh.cs

- Store · class · L7-L161 — public sealed partial class Store
- RefreshFeedAsync · method · L9-L14 — public Task<FeedReport> RefreshFeedAsync(string source,string show,int season,Uri url,bool authorized,CancellationToken token=default)
- RefreshDetailAsync · method · L16-L21 — public Task<FeedReport> RefreshDetailAsync(string source,string show,int season,Uri url,bool authorized,CancellationToken token=default)
- RefreshFeedCore · method · L24-L26 — internal Task<FeedReport> RefreshFeedCore(string source,string show,int season,Uri url,bool authorized,
- RefreshWatchedFeedCore · method · L28-L30 — internal Task<FeedReport> RefreshWatchedFeedCore(string source,string show,int season,Uri url,bool authorized,
- ValidateFeedAddress · method · L32-L42 — static void ValidateFeedAddress(string source,string show,int season,Uri url)
- ReadFeedResponse · method · L43-L160 — async Task<FeedReport> ReadFeedResponse(string source,string show,int season,Uri url,bool authorized,
