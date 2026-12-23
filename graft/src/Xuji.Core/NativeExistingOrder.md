# src/Xuji.Core/NativeExistingOrder.cs

- NativeCreator · class · L5-L139 — public sealed partial class NativeCreator
- RequireFree · method · L6-L10 — static void RequireFree(JsonElement item)
- OrderMember · class · L11-L11 — internal sealed record OrderMember(long Aid,long Id,int Episode,string Title);
- ExistingSection · method · L12-L60 — internal static (string Section,OrderMember[] Rows) ExistingSection(JsonElement detail,long section,long uid,
- RepairExistingOrder · method · L63-L138 — internal async Task<string> RepairExistingOrder(string database,CreatorDirectory snapshot,long collection,
