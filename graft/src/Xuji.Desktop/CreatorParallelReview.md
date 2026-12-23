# src/Xuji.Desktop/CreatorParallelReview.cs

- CreatorWorkspace · class · L6-L136 — public sealed partial class CreatorWorkspace
- ParallelReviewRunning · variable · L9-L9 — bool ParallelReviewRunning=>concurrentRender!=null;
- ParallelReviewLabel · variable · L10-L10 — string ParallelReviewLabel=>focusedLabel+(ParallelReviewRunning?" · 后台出片"+concurrentEpisode:"");
- CancelParallelReview · method · L12-L15 — void CancelParallelReview()
- EligibleForParallel · method · L17-L21 — internal static bool EligibleForParallel(NativeReview row,CreatorQueueItem? uploading,CreatorDirectory directory)=>
- BeginParallelReview · method · L23-L32 — void BeginParallelReview(NativeAutoSlot permit,NativeIdentity owner,CreatorQueueItem? uploading)
- PrepareInBackground · method · L36-L135 — async Task PrepareInBackground(NativeAutoSlot permit,NativeIdentity owner,CreatorDirectory directory,
