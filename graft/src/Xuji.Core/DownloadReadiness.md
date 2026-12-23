# src/Xuji.Core/DownloadReadiness.cs

- DownloadReadiness · class · L5-L29 — public sealed record DownloadReadiness(int Tracked,int Downloads,int Uploads,int Bound,int ExactPrimary,
- Unbound · variable · L8-L8 — public int Unbound=>Downloads-Bound;
- Next · method · L9-L28 — public string Next(bool sharedTail,bool receiving,bool watching)
- Store · class · L31-L97 — public sealed partial class Store
- DownloadSummary · method · L32-L96 — public DownloadReadiness DownloadSummary(CancellationToken token=default)
