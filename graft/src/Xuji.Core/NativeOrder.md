# src/Xuji.Core/NativeOrder.cs

- NativeOrder · class · L11-L106 — public static class NativeOrder
- IsConflict · method · L15-L15 — internal static bool IsConflict(InvalidDataException ex)=>ex.Data.Contains(Conflict);
- Invalid · method · L16-L16 — static InvalidDataException Invalid()=>new("小节身份、成员或集号不完整或有冲突，未调整顺序。"){Data={[Conflict]=true}};
- Field · method · L17-L17 — static JsonElement Field(JsonElement r,string key)=>r.ValueKind==JsonValueKind.Object&&r.TryGetProperty(key,out var v)?v:default;
- Absent · method · L18-L18 — static bool Absent(JsonElement v)=>v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
- Id · method · L19-L19 — static long Id(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out long n)&&n is >0 and <=9007199254740991?n:throw Invalid();
- Match · method · L20-L23 — static void Match(JsonElement row,string key,long expected)
- Number · method · L24-L36 — static int Number(string s)
- TryNumber · method · L38-L41 — internal static bool TryNumber(Match label,out int number)
- Episode · method · L42-L56 — static int Episode(JsonElement row,JsonElement archive)
- RequireEmpty · method · L58-L68 — internal static void RequireEmpty(JsonElement detail)
- Plan · method · L70-L71 — public static long[] Plan(JsonElement sectionData,long sectionId,long[] expectedAids)=>
- Plan · method · L73-L105 — internal static long[] Plan(JsonElement sectionData,long sectionId,long[] expectedAids,long targetAid,int targetEpisode,
