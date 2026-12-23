# src/Xuji.Core/MigrationSemantics.cs

- MigrationSource · class · L6-L85 — internal sealed partial class MigrationSource
- Project · method · L10-L12 — void Project(string group,string key,string text,string? fact=null,long? history=null)
- Yes · method · L13-L13 — static string Yes(bool value)=>value?"是":"否";
- ObserveRights · method · L14-L22 — void ObserveRights(JsonElement row,string id,bool tracking,bool preference,bool listed,bool requested,bool rules)
- Reason · method · L23-L34 — static string Reason(string reason)=>reason switch
- Boundary · method · L35-L42 — static string Boundary(JsonElement row)
- Replacement · method · L43-L58 — static string Replacement(JsonElement row)
- ObserveLedger · method · L59-L84 — void ObserveLedger(string kind,string key,JsonElement row,string idx,string season,string ep,bool orphan,bool seasonMissing)
- Store · class · L86-L95 — public sealed partial class Store
- MigrationSemantics · method · L87-L94 — public List<MigrationDiff> MigrationSemantics()
