# src/Xuji.Core/NativeReconcile.cs

- Store · class · L4-L20 — public sealed partial class Store
- CollectionReceipts · method · L5-L6 — internal NativePost[] CollectionReceipts(NativePost row)=>NativePosts(row.Uid)
- ReserveCollectionOrder · method · L10-L19 — internal NativePost? ReserveCollectionOrder(NativePost row,NativePost[] observed)=>Atomic<NativePost?>(()=>
- NativeCreator · class · L22-L149 — public sealed partial class NativeCreator
- Reconcile · method · L25-L25 — public Task<string> Reconcile(string database,NativePost saved,CancellationToken ct)=>Reconcile(database,saved,ct,null);
- Reconcile · method · L26-L141 — internal async Task<string> Reconcile(string database,NativePost saved,CancellationToken ct,NativeAutoSlot? grant)
- ValidateSection · method · L142-L148 — static string ValidateSection(JsonElement detail,long section,long collection)
