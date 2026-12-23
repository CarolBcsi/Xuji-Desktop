# src/Xuji.Core/FeedDownload.cs

- FeedDownloadRequest · class · L10-L11 — public sealed record FeedDownloadRequest(string Show,int Season,int Episode,Uri Url,bool Authorized,long Generation,
- FeedDownloadResult · class · L12-L12 — public sealed record FeedDownloadResult(string Path,long Bytes,string Sha256,long Resumed,MediaInfo Media);
- Store · class · L14-L287 — public sealed partial class Store
- FeedCheckpoint · class · L16-L16 — sealed record FeedCheckpoint(string Tag,long Total,string Prefix);
- FeedKey · method · L17-L17 — static string FeedKey(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
- PublicFeedAddress · method · L21-L29 — internal static bool PublicFeedAddress(IPAddress address)
- FeedTransport · method · L30-L44 — internal static SocketsHttpHandler FeedTransport()=>new()
- DownloadFeedAsync · method · L45-L46 — public Task<FeedDownloadResult> DownloadFeedAsync(FeedDownloadRequest request,CancellationToken cancellationToken=default,
- DownloadVerifiedFeed · method · L47-L71 — internal Task<FeedDownloadResult> DownloadVerifiedFeed(FeedDownloadRequest request,CancellationToken cancellationToken,
- DownloadFeedCore · method · L72-L286 — internal async Task<FeedDownloadResult> DownloadFeedCore(FeedDownloadRequest request,HttpMessageHandler transport,
