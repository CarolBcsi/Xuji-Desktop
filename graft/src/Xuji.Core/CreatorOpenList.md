# src/Xuji.Core/CreatorOpenList.cs

- CreatorOpenVideo · class · L7-L8 — public sealed record CreatorOpenVideo(string ResourceId,string Title,string Bvid,long? Aid,
- CreatorOpenList · class · L12-L163 — public static class CreatorOpenList
- Batch · class · L15-L15 — sealed record Batch(int Total,int Size,CreatorOpenVideo[] Rows);
- ReadAsync · method · L19-L71 — public static async Task<CreatorOpenVideo[]> ReadAsync(HttpClient client,
- Fetch · method · L73-L105 — static async Task<Batch> Fetch(HttpClient client,int page,CancellationToken token)
- Field · method · L107-L108 — static JsonElement Field(JsonElement obj,string name)=>
- Text · method · L109-L114 — static string Text(JsonElement obj,string key,int limit)
- OptionalInt · method · L115-L118 — static int? OptionalInt(JsonElement obj,string key)
- IsBvid · method · L119-L120 — static bool IsBvid(string id)=>id.Length==12&&id.StartsWith("BV",StringComparison.Ordinal)
- ParseVideo · method · L121-L162 — static CreatorOpenVideo ParseVideo(JsonElement obj)
