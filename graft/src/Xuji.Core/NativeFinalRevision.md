# src/Xuji.Core/NativeFinalRevision.cs

- Store · class · L3-L76 — public sealed partial class Store
- FinalReceipt · method · L7-L10 — static bool FinalReceipt(NativePost post,NativeReview row)=>post.Uid==row.Uid&&post.Collection==row.Collection&&
- ValidRevisionDigest · method · L11-L11 — static bool ValidRevisionDigest(string? text)=>text is {Length:64}&&text.All(char.IsAsciiHexDigit);
- RefersTo · method · L12-L14 — static bool RefersTo(NativeReplacementOrigin origin,NativeReview row)=>origin.Kind==null&&
- SameBinding · method · L15-L16 — static bool SameBinding(NativeReplacementOrigin a,NativeReplacementOrigin b)=>a.ShowId==b.ShowId&&
- SameRevisionRun · method · L17-L18 — static bool SameRevisionRun(NativeReview a,NativeReview b)=>a.Uid==b.Uid&&a.Collection==b.Collection&&
- ConsistentFinalDirectory · method · L22-L35 — static bool ConsistentFinalDirectory(NativeReview row,NativePost post,NativeReview[] records,CreatorDirectory directory)
- SecondDraft · method · L37-L61 — static NativeReview? SecondDraft(NativeReview row,NativePost current,NativeReview[] records,NativePost[] previous)
- StopReceiptsConfirmed · method · L62-L75 — static bool StopReceiptsConfirmed(NativeReview row,NativePost post,NativeReview[] records,NativePost[] history)
