# src/Xuji.Core/NativeSubmission.cs

- NativeSubmission · class · L5-L26 — public sealed class NativeSubmission
- NativeSubmission · method · L14-L18 — internal NativeSubmission(NativeCreator creator,NativeIdentity account,CreatorDirectory snapshot,
- SubmitAsync · method · L19-L25 — public Task<NativePost> SubmitAsync(string database,IProgress<NativeProgress> progress,CancellationToken token,byte[]? cover=null)
- NativeCreator · class · L27-L53 — public sealed partial class NativeCreator
- SubmissionBlock · method · L28-L48 — public string? SubmissionBlock(CreatorQueueItem? item,NativeCategory? category,string? hash,bool original,string source)
- PrepareSubmission · method · L49-L52 — public NativeSubmission PrepareSubmission(CreatorQueueItem item,NativeCategory category,string hash,bool original,string source)
- NativeReceiptView · class · L55-L69 — public sealed record NativeReceiptView(string Title,string Stage,string Online,string Collection,int Episode,long Aid,string Bvid,DateTimeOffset Updated,string Message)
- From · method · L56-L68 — public static NativeReceiptView From(NativePost saved,CreatorDirectory? directory)
