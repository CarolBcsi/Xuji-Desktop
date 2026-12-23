# src/Xuji.Core/GiriPlayback.cs

- GiriPlayback · class · L8-L9 — internal sealed record GiriPlayback(SourceRoute Route,PublicVodTarget Target,Uri Manifest,string Language,
- Store · class · L11-L119 — public sealed partial class Store
- IsGiriEpisode · method · L12-L13 — internal static bool IsGiriEpisode(SourceRoute route)=>route.Source==PublicIndexSource&&
- CheckGiriSelection · method · L15-L25 — void CheckGiriSelection(SourceRoute route,PublicVodTarget target,long generation,long policy)
- ResolveGiriPlaybackAsync · method · L27-L81 — internal async Task<GiriPlayback> ResolveGiriPlaybackAsync(SourceRoute route,CancellationToken ct,
- SaveGiriEpisodeAsync · method · L83-L118 — internal async Task<string> SaveGiriEpisodeAsync(GiriPlayback selection,string folder,
