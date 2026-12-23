# src/Xuji.Desktop/CreatorWorkspaceMcpAccount.cs

- CreatorWorkspace · class · L7-L298 — public sealed partial class CreatorWorkspace
- HandleMcpAccountControl · method · L9-L142 — internal CreatorReply? HandleMcpAccountControl(CreatorControlRequest request)
- RequirePagedReceiptArguments · method · L144-L162 — static void RequirePagedReceiptArguments(JsonElement arguments, out int offset, out int limit, out long? collectionId)
- AccountSummary · method · L164-L170 — object AccountSummary(NativeIdentity? owner) => new
- DirectorySummary · method · L172-L182 — static object DirectorySummary(long? uid, CreatorDirectory? directory)
- DirectoryState · method · L184-L190 — static string DirectoryState(CreatorDirectory? directory)
- CollectionRow · method · L192-L220 — static object CollectionRow(DirectorySeason group, CreatorDirectory directory, NativePost[] posts,
- ReceiptRow · method · L222-L247 — static object ReceiptRow(NativePost post, CreatorDirectory? directory, IReadOnlyDictionary<long, NativeReview> reviews)
- LatestReviews · method · L249-L250 — static IReadOnlyDictionary<long, NativeReview> LatestReviews(IEnumerable<NativeReview> rows) =>
- NormalizeReviewState · method · L252-L267 — static string NormalizeReviewState(NativeReview? review)
- NormalizeReceiptStage · method · L269-L275 — static string NormalizeReceiptStage(string value) => value switch
- NormalizeOnlineState · method · L277-L284 — static string NormalizeOnlineState(string value) => value switch
- CollectionState · method · L286-L290 — static string CollectionState(int? state) => state switch
- SafeLabel · method · L292-L297 — static string SafeLabel(string? value, int maximum)
