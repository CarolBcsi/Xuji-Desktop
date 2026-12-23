# src/Xuji.Core/NativeMembers.cs

- NativeMembers · class · L7-L116 — public sealed record NativeMembers(long Id,string Title,int? Count,long[]? Members,long? OnlySection)
- Project · method · L8-L8 — public string Project()=>JsonSerializer.Serialize(new{code=0,id=Id,title=Title,count=Count,members=Members});
- Field · method · L9-L10 — static JsonElement Field(JsonElement row,string name)=>
- Missing · method · L11-L11 — static bool Missing(JsonElement v)=>v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
- List · method · L12-L15 — static JsonElement List(JsonElement row,string key)
- Number · method · L16-L17 — static long Number(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out long n)&&
- Size · method · L18-L29 — static int? Size(JsonElement row)
- Available · method · L30-L33 — static bool Available(JsonElement item)
- ReadAsync · method · L34-L115 — public static async Task<NativeMembers> ReadAsync(long id,long uid,JsonElement data,
