# src/Xuji.Core/WatchCounts.cs

- WatchCount · class · L5-L5 — public sealed record WatchCount(int Episodes,int Latest,int Attachments,int Received,int Rendered,int Gaps);
- Store · class · L7-L96 — public sealed partial class Store
- WatchTotals · class · L10-L14 — sealed class WatchTotals
- Summary · method · L12-L13 — public WatchCount Summary()=>new(Seen.Count,Seen.Select(x=>x.Episode).DefaultIfEmpty().Max(),
- WatchCounts · method · L16-L95 — public Dictionary<string,WatchCount> WatchCounts()
