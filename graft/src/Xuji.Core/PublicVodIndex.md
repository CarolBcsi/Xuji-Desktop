# src/Xuji.Core/PublicVodIndex.cs

- PublicVodTarget · class · L8-L8 — public sealed record PublicVodTarget(string Show,int Subject,int Work,string Title,int SiteEpisode,int Episode,string Line);
- PublicVodIndex · class · L10-L83 — public static class PublicVodIndex
- ResolveAsync · method · L15-L31 — public static async Task<Uri> ResolveAsync(PublicVodTarget target,CancellationToken token)
- Validate · method · L33-L40 — static void Validate(PublicVodTarget t)
- Parse · method · L43-L82 — internal static Uri Parse(PublicVodTarget target,ReadOnlyMemory<byte> body)
