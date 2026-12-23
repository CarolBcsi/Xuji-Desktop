# src/Xuji.Desktop/CreatorFocusedReview.cs

- CreatorWorkspace · class · L6-L248 — public sealed partial class CreatorWorkspace
- ResetFocusedReviews · method · L17-L23 — void ResetFocusedReviews()
- Handoff · method · L24-L29 — void Handoff(string message)
- CanStartFromSnapshot · method · L31-L40 — bool CanStartFromSnapshot(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CreatorDirectory current)
- DueReviews · method · L42-L63 — NativePost[] DueReviews(NativeIdentity user,NativeAutoSlot grant,CreatorDirectory directory,CreatorQueueItem? uploading)
- ReadTargets · method · L65-L94 — async Task<NativeDirectoryPrefetch?> ReadTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
- TransferWithReviews · method · L98-L151 — async Task<NativePost> TransferWithReviews(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
- CheckTargetScope · method · L153-L159 — void CheckTargetScope(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CancellationToken ct)
- ApplyReviewChanges · method · L160-L172 — void ApplyReviewChanges(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,HashSet<long> ids)
- ContinueWithTargets · method · L174-L247 — async Task<bool> ContinueWithTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
