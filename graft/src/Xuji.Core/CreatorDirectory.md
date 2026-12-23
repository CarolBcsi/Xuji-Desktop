# src/Xuji.Core/CreatorDirectory.cs

- DirectoryVideo · class · L5-L5 — public sealed record DirectoryVideo(long Aid,string Bvid,string Title,int State,string Reason);
- DirectorySeason · class · L6-L6 — public sealed record DirectorySeason(long Id,string Title,int? State,int? Count,long[] Members,bool Complete);
- CreatorDirectory · class · L10-L171 — public sealed record CreatorDirectory(DateTimeOffset Captured,DirectoryVideo[] Videos,DirectorySeason[] Seasons,int Pages)
- Refreshable · method · L12-L12 — internal static bool Refreshable(Exception e)=>e.Data.Contains(changedDuringRead);
- ReadChanged · method · L13-L13 — static InvalidDataException ReadChanged(string message,Exception? inner=null)=>new(message,inner){Data={[changedDuringRead]=true}};
- Id · method · L14-L17 — static long Id(JsonElement value)
- Title · method · L18-L23 — static string Title(JsonElement row)
- Optional · method · L24-L25 — static int? Optional(JsonElement row,string key)=>
- Count · method · L26-L29 — static int? Count(JsonElement row)
- Parse · method · L30-L45 — static JsonElement Parse(string json)
- ReadAsync · method · L50-L170 — public static async Task<CreatorDirectory> ReadAsync(Func<string,int,long,CancellationToken,Task<string>> fetch,
