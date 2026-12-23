# src/Xuji.Core/NativeReviewMedia.cs

- ReviewMediaSource · class · L3-L6 — internal sealed record ReviewMediaSource(string Source,string SourceDigest,string Output,string OutputDigest,
- Restart · variable · L5-L5 — internal NativeReview? Restart {get;init;}
- NativeReviewMedia · class · L8-L116 — internal static class NativeReviewMedia
- CreateRevisionRequest · method · L9-L18 — internal static CutRequest CreateRevisionRequest(Store db,NativeReview row,string source,string tail,string output,
- SourceFile · method · L19-L22 — internal static string SourceFile(string file)
- OutputFolder · method · L23-L27 — internal static string OutputFolder(long uid)
- ValidateOutput · method · L30-L39 — internal static void ValidateOutput(NativeReview row,string source,string? tail,string output)
- RenderAsync · method · L40-L115 — internal static async Task<CutResult?> RenderAsync(string database,NativeReview row,CreatorDirectory directory,
- Store · class · L118-L186 — public sealed partial class Store
- RevisionSourceDigestAsync · method · L119-L119 — internal static Task<string> RevisionSourceDigestAsync(FileStream source,CancellationToken ct)=>MirrorHash(source,ct);
- ReviewMatchesLocal · method · L123-L141 — bool ReviewMatchesLocal(NativeReview row,NativePost post,RenderEvidence evidence,string source)
- FindReviewMedia · method · L142-L170 — internal ReviewMediaSource? FindReviewMedia(NativeReview row,CancellationToken ct)
- VerifyReviewMedia · method · L171-L185 — internal async Task<bool> VerifyReviewMedia(ReviewMediaSource media,string encoder,CancellationToken ct)
