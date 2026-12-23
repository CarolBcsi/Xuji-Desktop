# src/Xuji.Core/TrackingDelta.cs

- WatchDifference · class · L5-L9 — public sealed record WatchDifference(string Id,string Name,int Season,int Subject,string Permission,
- FreshLocal · variable · L7-L7 — public bool FreshLocal {get;init;}
- SubjectLabel · variable · L8-L8 — public string SubjectLabel=>Subject>0?Subject.ToString():"待关联";
- TrackProof · class · L10-L10 — internal sealed record TrackProof(DateTimeOffset At,string Title,int Season,int Subject,CalendarEpisode[] Air,SourceCheck[] Sites);
- Store · class · L12-L188 — public sealed partial class Store
- InitComparison · method · L13-L17 — void InitComparison()=>Exec("""
- Proof · method · L18-L22 — TrackProof? Proof(string show)
- Ordinal · method · L23-L27 — int Ordinal(ShowRow show,BangumiEntry? entry)
- CalendarShift · method · L28-L31 — internal static int CalendarShift(string title,IEnumerable<int> episodes,CalendarEpisode[] calendar)
- MappedSeasonOffset · method · L32-L46 — internal static int MappedSeasonOffset(IEnumerable<int> episodes,CalendarEpisode[] calendar)
- LoadAir · method · L48-L64 — async Task<CalendarEpisode[]> LoadAir(string show,int subject,CancellationToken token)
- SaveProof · method · L66-L72 — internal void SaveProof(ShowRow show,int season,int subject,CalendarEpisode[] air,SourceCheck[] sources)
- Difference · method · L73-L96 — internal static WatchDifference Difference(ShowRow s,int season,int subject,TrackProof? proof,int[]? local,DateTimeOffset now)
- TrackingComparison · method · L97-L135 — public WatchDifference[] TrackingComparison(string? folder,CancellationToken token=default)
- ReportPreview · method · L136-L148 — static Dictionary<string,TrackProof> ReportPreview()
- InspectTrackedAsync · method · L149-L187 — public async Task InspectTrackedAsync(IProgress<string>? progress,CancellationToken token)
