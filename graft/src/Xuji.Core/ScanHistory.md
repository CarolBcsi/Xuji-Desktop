# src/Xuji.Core/ScanHistory.cs

- ScanRound · class · L6-L13 — public sealed record ScanRound(long Id,string Site,string Lane,DateTimeOffset Checked,DateTimeOffset? Captured,
- Ratio · variable · L9-L9 — public string Ratio=>Captured==null?"—":$"{Valid}/{Total}";
- Channel · variable · L10-L10 — public string Channel=>Lane=="today"?"当日快线":"全站主线";
- Time · variable · L11-L11 — public string Time=>Checked.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm:ss");
- SourceTime · variable · L12-L12 — public string SourceTime=>Captured?.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss")??"未取得";
- Store · class · L14-L112 — public sealed partial class Store
- InitScanHistory · method · L15-L23 — void InitScanHistory()=>Exec("""
- SaveScanRound · method · L26-L34 — void SaveScanRound(string site,string lane,DateTimeOffset now,DateTimeOffset? captured,ScanReport report,
- RecordReadError · method · L35-L38 — void RecordReadError(string site,string lane,DateTimeOffset now,string message)
- IgnoredRound · method · L39-L44 — ScanReport IgnoredRound(SiteScan scan,DateTimeOffset now,int total,string note)
- RecordUnchangedScan · method · L48-L51 — void RecordUnchangedScan(SiteScan scan,DateTimeOffset now,CancellationToken token)
- FinishRound · method · L53-L91 — ScanReport FinishRound(SiteScan scan,DateTimeOffset now,SiteDetail[] rows,int valid,int failed,int skipped,
- ScanHistory · method · L93-L111 — public List<ScanRound> ScanHistory(DateTimeOffset now,string site="",string lane="",long before=long.MaxValue)
