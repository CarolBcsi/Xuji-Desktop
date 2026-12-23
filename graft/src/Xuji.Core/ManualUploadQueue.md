# src/Xuji.Core/ManualUploadQueue.cs

- ManualUploadQueueEntry · class · L3-L3 — public sealed record ManualUploadQueueEntry(string Collection,int Episode,bool Removed,int Position);
- Store · class · L5-L101 — public sealed partial class Store
- ManualUploadQueueTable · method · L6-L11 — void ManualUploadQueueTable()=>Exec("""
- ManualUploadQueue · method · L13-L25 — public ManualUploadQueueEntry[] ManualUploadQueue(long uid)
- SetManualUploadQueueItem · method · L27-L41 — public void SetManualUploadQueueItem(long uid,string collection,int episode,bool removed,int position)
- ReorderManualUploadQueue · method · L42-L44 — public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered)
- ReorderManualUploadQueue · method · L45-L71 — public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered,
- SaveManualUploadQueueState · method · L72-L100 — public void SaveManualUploadQueueState(long uid,IReadOnlyList<(string Collection,int Episode)> activeOrder,
