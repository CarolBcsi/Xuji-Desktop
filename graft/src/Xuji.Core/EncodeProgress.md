# src/Xuji.Core/EncodeProgress.cs

- IRenderStageProgress · interface · L8-L10 — public interface IRenderStageProgress : IProgress<string>
- ReportStage · method · L9-L9 — void ReportStage(string message,double fraction);
- EncodeProgress · class · L12-L68 — internal sealed class EncodeProgress(IProgress<string>? target,string label,double total,
- LastAdvance · variable · L16-L16 — internal long LastAdvance=>Volatile.Read(ref lastAdvance);
- Create · method · L17-L18 — internal static EncodeProgress? Create(IProgress<string>? sink,string label,double seconds)=>
- ForVerification · method · L20-L21 — internal static EncodeProgress ForVerification(IProgress<string>? sink,double seconds)=>
- Clock · method · L22-L25 — static string Clock(double seconds)
- ReadAsync · method · L26-L67 — internal async Task<string> ReadAsync(StreamReader pipe)
