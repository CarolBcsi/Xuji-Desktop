# src/Xuji.Core/NativeSeriesHold.cs

- NativeSeriesHold · class · L5-L6 — internal sealed record NativeSeriesHold(long Uid,long Collection,string Show,int Subject,string Title,string Reason,
- Store · class · L8-L112 — public sealed partial class Store
- SeriesHoldTable · method · L9-L13 — void SeriesHoldTable()=>Exec("""
- NativeSeriesHolds · method · L15-L27 — internal NativeSeriesHold[] NativeSeriesHolds(long uid)
- SeriesUploadHeld · method · L29-L33 — internal bool SeriesUploadHeld(string show)
- LastSeriesSequence · method · L34-L37 — long LastSeriesSequence(long uid,long collection)
- TryHoldSeries · method · L41-L70 — void TryHoldSeries(long uid,long collection,NativePost[] posts)
- ResumeSeriesUpload · method · L71-L74 — internal void ResumeSeriesUpload(long uid,NativeSeriesHold hold)=>Atomic(()=>
- ResumeSeriesUpload · method · L75-L92 — internal int ResumeSeriesUpload(long uid,NativeSeriesHold hold,CreatorDirectory directory,EpisodeSplit? split,CancellationToken ct)=>Atomic(()=>
- ResumeSeriesUploadInside · method · L93-L95 — internal void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold)
- ResumeSeriesUploadInside · method · L96-L111 — void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold,EpisodeSplit? split,int[]? episodes)
