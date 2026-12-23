# src/Xuji.Core/SampleArchive.cs

- Store · class · L3-L87 — public sealed partial class Store
- InitSampleArchive · method · L6-L14 — void InitSampleArchive()
- VerifiedSample · method · L15-L26 — Delivery VerifiedSample(long id,bool writing)
- ReadSampleArchive · method · L27-L49 — CollectionSnapshot ReadSampleArchive(Store platform,Delivery selected)
- SampleTransaction · method · L50-L55 — T SampleTransaction<T>(long id,bool writing,Func<Store,Delivery,CollectionSnapshot,T> action)=>WithCollectionPage(SampleAccount,()=>Atomic(()=>
- SampleSnapshot · method · L56-L56 — public CollectionSnapshot SampleSnapshot(long id)=>SampleTransaction(id,false,(_,_,snapshot)=>snapshot);
- PublishSample · method · L57-L61 — public void PublishSample(long id)=>SampleTransaction(id,true,(platform,d,snapshot)=>
- ApplySampleOrder · method · L62-L62 — public CollectionSnapshot ApplySampleOrder(long id,CollectionSnapshot preview)=>WithCollectionPage(SampleAccount,()=>ApplyOrderUnderLease(id,preview));
- ApplyOrderUnderLease · method · L63-L78 — CollectionSnapshot ApplyOrderUnderLease(long id,CollectionSnapshot preview)
- SaveOrder · method · L79-L86 — static void SaveOrder(Store platform,Delivery d,CollectionSnapshot current,long[] order)
