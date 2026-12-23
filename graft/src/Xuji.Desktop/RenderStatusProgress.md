# src/Xuji.Desktop/RenderStatusProgress.cs

- RenderStatusProgress · class · L10-L60 — internal sealed class RenderStatusProgress : IRenderStageProgress,IDisposable
- Update · class · L11-L11 — sealed record Update(string Text,double? Fraction,long Received);
- RenderStatusProgress · method · L25-L33 — public RenderStatusProgress(TextBlock status,ProgressBar bar,Func<bool> current,string task="")
- Report · method · L34-L34 — public void Report(string message)=>Volatile.Write(ref latest,new(message,null,elapsed.ElapsedMilliseconds/1000));
- ReportStage · method · L35-L36 — public void ReportStage(string message,double fraction)=>Volatile.Write(ref latest,new(message,
- Time · variable · L37-L37 — string Time=>$"{(int)elapsed.Elapsed.TotalHours:00}:{elapsed.Elapsed:mm\\:ss}";
- Refresh · method · L38-L52 — void Refresh(object? sender,EventArgs args)
- Finish · method · L53-L53 — internal string Finish(){Dispose();return "出片用时 "+Time;}
- Dispose · method · L54-L59 — public void Dispose()
