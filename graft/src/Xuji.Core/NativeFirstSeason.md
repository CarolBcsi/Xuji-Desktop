# src/Xuji.Core/NativeFirstSeason.cs

- Store · class · L3-L49 — public sealed partial class Store
- GuardSeasonPermission · method · L4-L26 — internal void GuardSeasonPermission(SeasonCandidate candidate)
- CheckSeasonAttempt · method · L28-L32 — internal void CheckSeasonAttempt(long uid,SeasonCandidate candidate)
- ReserveSeason · method · L35-L48 — internal void ReserveSeason(long uid,SeasonCandidate candidate,bool automatic)=>Atomic(()=>
- NativeCreator · class · L51-L128 — public sealed partial class NativeCreator
- FirstSeasonTarget · method · L52-L73 — internal static DirectorySeason? FirstSeasonTarget(CreatorDirectory directory,SeasonCandidate candidate,CreatorQueueItem item)
- EnsureFirstSeasonAsync · method · L75-L127 — internal async Task<(string Show,long Collection)?> EnsureFirstSeasonAsync(string database,long uid,
