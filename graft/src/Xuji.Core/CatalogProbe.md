# src/Xuji.Core/CatalogProbe.cs

- CatalogSnapshot · class · L8-L8 — public sealed record CatalogSnapshot(SiteScan Main,SiteScan? Today,string Fingerprint);
- CatalogProbe · class · L10-L127 — public static class CatalogProbe
- Id · method · L15-L15 — static bool Id(string? value)=>value is {Length:>0 and <=64}&&value.All(char.IsAsciiLetterOrDigit);
- Folder · method · L16-L40 — public static string Folder(string directory)
- Index · method · L41-L48 — static FileStream Index(string file)
- Zoned · method · L49-L50 — static bool Zoned(JsonElement root,string name)=>root.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String&&
- Validate · method · L51-L72 — static SiteScan Validate(byte[] bytes,string site,DateTimeOffset now)
- Read · method · L73-L74 — public static CatalogSnapshot Read(string directory,string expectedSite,DateTimeOffset now,CancellationToken token=default)=>
- ReadScheduled · method · L75-L126 — internal static CatalogSnapshot ReadScheduled(string directory,string expectedSite,DateTimeOffset now,CancellationToken token,bool fastOnly)
