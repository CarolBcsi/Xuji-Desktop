# src/Xuji.Core/OwnerChannel.cs

- ReleasedEpisode · class · L9-L9 — public sealed record ReleasedEpisode(int Episode,string Path,long Bytes);
- OwnerChannel · class · L10-L57 — public sealed record OwnerChannel(string Work,int Season,string Title,ReleasedEpisode[] Released)
- Export · method · L12-L22 — public static string Export(IEnumerable<FsdmFeedTarget> selected)
- Validate · method · L23-L38 — public static void Validate(OwnerChannel[] rows)
- Rss · method · L39-L56 — public string Rss()
