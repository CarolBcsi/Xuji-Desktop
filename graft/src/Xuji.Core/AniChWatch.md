# src/Xuji.Core/AniChWatch.cs

- AniChWatchWork · class · L5-L7 — internal sealed record AniChWatchWork(long Id,string Title,int[] Episodes)
- Link · variable · L6-L6 — internal string Link=>"AniCh-"+Id.ToString(CultureInfo.InvariantCulture);
- AniChWatchLine · class · L10-L12 — internal sealed record AniChWatchLine(string Line,PlayMedia Media,double? Seconds,AniChLine Origin)
- ToString · method · L11-L11 — public override string ToString()=>Line;
- Store · class · L14-L208 — public sealed partial class Store
- AniChWatchHost · variable · L15-L15 — internal static string AniChWatchHost=>new Uri(AniChClient.Origin).IdnHost;
- AniChSimplified · method · L16-L17 — internal static bool AniChSimplified(AniChLine line)=>
- AniChWatchGuard · method · L19-L26 — void AniChWatchGuard(Action guard,CancellationToken ct)
- AniChWatchQuery · method · L30-L47 — async Task<T> AniChWatchQuery<T>(Action guard,CancellationToken ct,Func<string,Action,Task<T>> read)
- AniChWatchWorkAsync · method · L49-L52 — internal Task<AniChWatchWork> AniChWatchWorkAsync(string show,int season,Action guard,CancellationToken ct)=>
- AniChWatchWorkCoreAsync · method · L54-L107 — internal async Task<AniChWatchWork> AniChWatchWorkCoreAsync(string show,int season,Action guard,CancellationToken ct,
- AniChWatchLinesAsync · method · L109-L132 — internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(SourceRoute route,Action guard,CancellationToken ct,
- MatchAniChEpisode · method · L134-L139 — internal static AniChLine[] MatchAniChEpisode(AniChLine[] lines,int original,int? seasonal)
- AniChWatchLinesAsync · method · L140-L153 — internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(long workId,string title,int episode,Action guard,CancellationToken ct,
- AniChWatchCandidatesAsync · method · L155-L207 — internal async Task<AniChWatchLine[]> AniChWatchCandidatesAsync(AniChLine[] lines,string title,int episode,
