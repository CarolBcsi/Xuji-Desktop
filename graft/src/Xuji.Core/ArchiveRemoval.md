# src/Xuji.Core/ArchiveRemoval.cs

- ArchiveRemoval · class · L3-L33 — public sealed record ArchiveRemoval(long Uid,NativeArchiveItem Row)
- MatchesBatch · method · L4-L16 — public static bool MatchesBatch(ArchiveRemoval[] targets,long uid,CreatorDirectory? directory)
- Matches · method · L17-L23 — public bool Matches(long uid,CreatorDirectory? directory)
- Review · method · L24-L32 — public string Review(long uid,CreatorDirectory? directory,DateTimeOffset since)
