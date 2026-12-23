# src/Xuji.Core/Delivery.cs

- Delivery · class · L5-L5 — public sealed record Delivery(long RenderId,string Show,int Season,int Episode,string Hash,string State,string Attempt,long Aid);
- Store · class · L6-L184 — public sealed partial class Store
- InitDeliveries · method · L8-L14 — void InitDeliveries()=>Exec("""
- EvidenceRecord · method · L17-L28 — static RenderEvidence EvidenceRecord(RenderJob job)
- EvidenceFor · method · L29-L39 — static RenderEvidence EvidenceFor(RenderJob job)
- DeliveryProof · method · L40-L57 — string DeliveryProof(RenderJob job,int season,int episode,string digest)
- OpenDelivery · method · L58-L58 — static FileStream OpenDelivery(RenderJob job)=>new(job.Output,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
- BindDelivery · method · L59-L91 — public void BindDelivery(long id,int season,int episode,long? expectedGeneration=null,CancellationToken token=default)
- Deliveries · method · L92-L92 — public List<Delivery> Deliveries()=>DeliveryProjection(false);
- DeliveryProjection · method · L94-L129 — List<Delivery> DeliveryProjection(bool historyOnly)
- ProcessDelivery · method · L130-L183 — public async Task ProcessDelivery(IOfflinePlatform platform,CancellationToken token,long? expectedGeneration=null)
