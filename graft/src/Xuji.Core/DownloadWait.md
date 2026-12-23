# src/Xuji.Core/DownloadWait.cs

- DownloadWaitRow · class · L3-L11 — public sealed record DownloadWaitRow(
- Part · variable · L6-L6 — public string Part=>$"S{Season} · 第 {Episode} 集";
- First · variable · L7-L7 — public string First=>FirstSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
- Duration · variable · L8-L9 — public string Duration=>Waiting.TotalDays>=1?$"{Waiting.Days} 天 {Waiting.Hours} 时 {Waiting.Minutes} 分":
- Retry · variable · L10-L10 — public string Retry=>RetryAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"—";
- DownloadWaitReport · class · L12-L12 — public sealed record DownloadWaitReport(DownloadWaitRow[] Rows,IReadOnlyDictionary<string,int> Excluded);
- Store · class · L14-L79 — public sealed partial class Store
- DownloadWaitStatus · method · L16-L22 — public DownloadWaitReport DownloadWaitStatus(DateTimeOffset now)
- WaitSnapshot · method · L23-L78 — DownloadWaitReport WaitSnapshot(DateTimeOffset now,Dictionary<string,int> excluded)
