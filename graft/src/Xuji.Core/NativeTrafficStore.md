# src/Xuji.Core/NativeTrafficStore.cs

- Store · class · L3-L106 — public sealed partial class Store
- TrafficDirectoryMatches · method · L4-L13 — internal static bool TrafficDirectoryMatches(NativeReview row,CreatorDirectory data,DateTimeOffset now,bool allowNormal=false)
- TrafficPreflight · method · L17-L36 — internal CreatorDirectory TrafficPreflight(NativeReview row,CreatorDirectory data,NativeAutoSlot grant)
- TrafficItem · method · L38-L48 — internal CreatorQueueItem? TrafficItem(NativeReview row,CreatorDirectory directory,NativeAutoSlot grant)
- ReserveTrafficEdit · method · L50-L64 — internal NativeReview ReserveTrafficEdit(NativeReview row,NativeArchiveReadback original,long seconds,CreatorDirectory data,
- RecordTrafficOutcome · method · L66-L70 — internal NativeReview RecordTrafficOutcome(NativeReview row,NativeEditOutcome outcome)=>Atomic(()=>
- RestoreUnsentEdits · method · L74-L87 — internal int RestoreUnsentEdits(long uid,CreatorDirectory directory)=>Atomic(()=>
- CheckTrafficEdit · method · L88-L94 — internal NativeReview CheckTrafficEdit(NativeReview row,CreatorDirectory data,NativeArchiveReadback detail)=>Atomic(()=>
- ApplyEdit · method · L95-L105 — NativeReview ApplyEdit(NativeReview row,NativeTrafficEdit edit)
