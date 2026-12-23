# src/Xuji.Core/NativeRepairPlan.cs

- NativeRepairItem · class · L9-L14 — internal sealed record NativeRepairItem(long Uid,string ShowId,int Subject,int Season,long Collection,
- LocalOnly · variable · L11-L11 — public bool LocalOnly=>true;
- Ready · variable · L12-L13 — public bool Ready=>Blocked.Length==0&&Evidence.Length>0&&Uid>0&&ShowId.Length>0&&Subject>0&&Season>0&&
- NativeRepairPlan · class · L16-L201 — internal static class NativeRepairPlan
- Observation · class · L17-L17 — sealed record Observation(long Aid,string Bvid,string Title,long Collection,string Name,int? State);
- Parsed · class · L18-L18 — sealed record Parsed(DirectoryVideo Video,string Name,int Episode);
- Owner · class · L19-L19 — sealed record Owner(ShowRow Row,long Collection,NativeAlias.Names Names);
- KnownReason · method · L26-L37 — internal static bool KnownReason(DirectoryVideo video)
- Complete · method · L39-L51 — internal static bool Complete(CreatorDirectory data)
- History · method · L54-L87 — static HashSet<Observation> History(long uid,DateTimeOffset before,DirectoryVideo[] wanted,CancellationToken ct)
- Parse · method · L89-L94 — static Parsed Parse(DirectoryVideo video)
- Build · method · L96-L108 — internal static NativeRepairItem[] Build(Store db,long uid,CreatorDirectory current,CancellationToken ct=default)
- Evaluate · method · L110-L200 — static NativeRepairItem[] Evaluate(Store db,long uid,CreatorDirectory data,HashSet<Observation> history,CancellationToken ct)
- Store · class · L203-L218 — public sealed partial class Store
- RepairBindings · method · L204-L217 — internal ReturnState[] RepairBindings(long uid)
