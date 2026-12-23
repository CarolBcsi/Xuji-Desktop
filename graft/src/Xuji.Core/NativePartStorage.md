# src/Xuji.Core/NativePartStorage.cs

- Store · class · L5-L99 — public sealed partial class Store
- PartCoverage · method · L8-L26 — internal HashSet<(long Collection,int Episode)> PartCoverage(long uid,CreatorQueueItem? active=null)
- CheckPartSlot · method · L27-L30 — internal void CheckPartSlot(NativePost post)
- ReserveSubmissionParts · method · L31-L57 — internal void ReserveSubmissionParts(NativePost post,CreatorQueueItem item)
- ReleaseParts · method · L58-L62 — internal void ReleaseParts(NativePost pending)
- PostedParts · method · L63-L70 — internal (int Count,string Original) PostedParts(NativePost post)
- ReviewParts · method · L71-L81 — internal static EpisodePart[]? ReviewParts(NativeReview row)
- SavePartRevision · method · L82-L98 — internal void SavePartRevision(NativeReview row,CutResult file,string sourceHash,EpisodePart[] parts)=>Atomic(()=>
