# src/Xuji.Core/PlaybackCaptions.cs

- PlaybackCaption · class · L3-L3 — public sealed record PlaybackCaption(string Line,string Detected,string Confirmed,string Effective,int[] Episodes);
- Store · class · L5-L85 — public sealed partial class Store
- ConfirmedCaption · method · L8-L15 — string ConfirmedCaption(SourceCandidate hit,string line)
- PlaybackMark · method · L16-L21 — EditionMark PlaybackMark(SourceCandidate hit,string line)
- PlaybackMark · method · L22-L27 — EditionMark PlaybackMark(SourceRoute route,string? actual=null)
- CanWatch · method · L28-L28 — internal static bool CanWatch(EditionMark mark)=>!mark.Extra&&mark.Language is "简中" or "简繁" or "繁中";
- WatchRank · method · L29-L29 — internal static int WatchRank(EditionMark mark)=>!CanWatch(mark)?2:EditionRule.HasHans(mark)?0:1;
- InspectPlaybackLinesAsync · method · L30-L31 — public Task<PlaybackCaption[]> InspectPlaybackLinesAsync(SourceCandidate hit,CancellationToken ct)=>
- InspectPlaybackLinesAsync · method · L32-L48 — async Task<PlaybackCaption[]> InspectPlaybackLinesAsync(SourceCandidate hit,CancellationToken ct,HttpMessageHandler? transport)
- SetPlaybackCaptionAsync · method · L49-L50 — public Task SetPlaybackCaptionAsync(SourceCandidate hit,string line,string caption,CancellationToken ct)=>
- SetPlaybackCaptionCoreAsync · method · L51-L82 — internal async Task SetPlaybackCaptionCoreAsync(SourceCandidate hit,string line,string caption,CancellationToken ct,HttpMessageHandler? transport)
- WatchLanguage · method · L83-L84 — string WatchLanguage(IntakeJob job,SourceRoute route)=>ReadWatch(job.Show,job.Season,job.Episode,job.Id) is {} saved
