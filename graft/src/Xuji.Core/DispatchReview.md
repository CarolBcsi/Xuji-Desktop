# src/Xuji.Core/DispatchReview.cs

- ReviewCheck · class · L3-L4 — public sealed record ReviewCheck(long EventId,string Attempt,string Show,int Season,int Episode,
- Store · class · L6-L150 — public sealed partial class Store
- InitReviewChecks · method · L9-L14 — void InitReviewChecks()=>Exec("""
- ReviewChecks · method · L16-L24 — public List<ReviewCheck> ReviewChecks()
- HasReviewQuota · method · L28-L36 — bool HasReviewQuota()
- RepairHold · method · L38-L55 — string? RepairHold()
- RepairStatus · method · L57-L61 — public string RepairStatus()
- NormalizePriority · method · L63-L73 — void NormalizePriority(long generation)
- HigherWorkPending · method · L75-L80 — bool HigherWorkPending()
- ReviewPick · class · L82-L82 — sealed record ReviewPick(DispatchRow Plan, ReviewEvent Source);
- ScheduledReviews · method · L83-L113 — IEnumerable<ReviewPick> ScheduledReviews(DispatchSettings selection,bool preview)
- NextAccountWork · method · L116-L123 — (DispatchRow? Plan,ReviewEvent? Review) NextAccountWork(DispatchSettings selection)
- CheckReviewReceipt · method · L125-L149 — async Task CheckReviewReceipt(DispatchRow plan,ReviewEvent source,long generation,IOfflinePlatform platform,CancellationToken token)
