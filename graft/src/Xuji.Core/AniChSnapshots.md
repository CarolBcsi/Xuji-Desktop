# src/Xuji.Core/AniChSnapshots.cs

- AniChSnapshots · class · L9-L102 — public static class AniChSnapshots
- Read · method · L13-L27 — static T Read<T>(string json, Func<JsonElement, T> parse)
- Fields · method · L29-L36 — static void Fields(JsonElement row, params ReadOnlySpan<string> allowed)
- Number · method · L38-L44 — static uint Number(JsonElement row, string field)
- Identity · method · L46-L54 — static AnimeSearchHit Identity(JsonElement row)
- Search · method · L56-L73 — public static AnimeSearchHit[] Search(string json) => Read(json, root =>
- Detail · method · L75-L101 — public static EpisodePack Detail(SourceCandidate hit, string json) => Read(json, root =>
