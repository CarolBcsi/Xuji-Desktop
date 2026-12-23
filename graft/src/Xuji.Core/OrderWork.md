# src/Xuji.Core/OrderWork.cs

- PendingOrder · class · L6-L10 — public sealed record PendingOrder(long Id,long RenderId,string Show,int Season,long Generation,string Status,
- Display · variable · L8-L9 — public string Display=>$"#{Id} · {Show} S{Season} · {Status} · {Note}"+
- Store · class · L11-L133 — public sealed partial class Store
- InitOrderWork · method · L14-L22 — void InitOrderWork()=>Exec("""
- PendingOrders · method · L23-L41 — public List<PendingOrder> PendingOrders()
- OrderPreview · method · L42-L49 — public CollectionSnapshot OrderPreview(PendingOrder selected)
- QueueSampleOrder · method · L50-L72 — public long QueueSampleOrder(long render,CollectionSnapshot preview,long expectedGeneration)
- CancelSampleOrder · method · L73-L78 — public bool CancelSampleOrder(long id)=>Atomic(()=>
- ProcessSampleOrder · method · L79-L132 — public bool ProcessSampleOrder(DateTimeOffset now,long generation)
