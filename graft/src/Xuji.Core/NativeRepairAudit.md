# src/Xuji.Core/NativeRepairAudit.cs

- NativeRepairRow · class · L6-L7 — public sealed record NativeRepairRow(string Show,string Episode,string Title,string OldAid,string OldBvid,
- NativeRepairAudit · class · L11-L118 — public static class NativeRepairAudit
- Owner · class · L12-L14 — sealed record Owner(ShowRow Show,NativeAlias.Names Names)
- Allowed · variable · L13-L13 — public bool Allowed=>Show.Tracking&&Show.Download&&Show.Upload;
- Video · class · L15-L15 — sealed record Video(DirectoryVideo Entry,string Name,int Number,DirectorySeason[] Groups,Owner[] Exact);
- Build · method · L17-L117 — public static NativeRepairRow[] Build(CreatorDirectory data,ShowRow[] shows,Dictionary<string,string[]> aliases,
