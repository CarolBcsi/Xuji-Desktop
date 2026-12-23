# src/Xuji.Core/WeekLabAssets.cs

- WeekLabAssets · class · L7-L102 — public static class WeekLabAssets
- Entry · class · L8-L8 — sealed record Entry(string Resource,string Folder,string Name,int Bytes,string Sha256);
- Read · method · L32-L41 — static byte[] Read(Entry entry)
- Prepare · method · L45-L45 — public static void Prepare(string root,DateTimeOffset now,CancellationToken token)=>Prepare(root,now,token,false);
- PrepareRenderAsync · method · L48-L60 — public static async Task PrepareRenderAsync(string root,DateTimeOffset now,string encoder,CancellationToken token)
- Prepare · method · L61-L101 — static void Prepare(string root,DateTimeOffset now,CancellationToken token,bool render)
