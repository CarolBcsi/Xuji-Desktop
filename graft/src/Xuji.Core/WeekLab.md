# src/Xuji.Core/WeekLab.cs

- WeekLabStep · class · L6-L6 — public sealed record WeekLabStep(string Stage,string Show,string Detail);
- WeekLabClip · class · L7-L7 — public sealed record WeekLabClip(string Show,string Title,string Provider,int Episode,string Output,string Hash,long Bytes,long Aid,string Bvid);
- WeekLabResult · class · L8-L8 — public sealed record WeekLabResult(string Root,WeekLabClip[] Clips,WeekLabStep[] Steps,bool Simulated);
- WeekLab · class · L10-L199 — public static class WeekLab
- RunAsync · method · L12-L13 — public static Task<WeekLabResult> RunAsync(string worker,string ffmpeg,bool simulate,IProgress<WeekLabStep> progress,CancellationToken token)=>
- Ensure · method · L15-L17 — static void Ensure(bool ok,string note)
- VerifyTools · method · L18-L30 — static void VerifyTools(string worker,string ffmpeg)
- Run · method · L32-L198 — static async Task<WeekLabResult> Run(string worker,string ffmpeg,bool simulate,IProgress<WeekLabStep> progress,CancellationToken external)
