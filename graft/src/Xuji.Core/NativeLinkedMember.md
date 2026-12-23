# src/Xuji.Core/NativeLinkedMember.cs

- NativeLinkedMember · class · L6-L81 — internal sealed record NativeLinkedMember(NativePost Previous,NativePost Current,NativeReview Prior,NativeReview Review)
- Same · method · L7-L8 — static bool Same(NativePost post,NativeReview review)=>post.Uid==review.Uid&&post.Aid==review.Aid&&
- Retained · method · L9-L10 — internal HashSet<long> Retained(DirectorySeason season,IReadOnlyDictionary<long,DirectoryVideo> videos)=>
- Authorized · method · L12-L24 — internal bool Authorized(Store db,ShowRow owner,CreatorDirectory batch)
- Match · method · L26-L80 — internal static NativeLinkedMember? Match(Store db,NativePost current,CreatorDirectory batch,ShowRow owner,NativeAlias.Names names,
- LinkedMemberAttempt · class · L85-L86 — internal sealed record LinkedMemberAttempt(NativePost Previous,NativePost Current,long Section,string Title,
- Store · class · L88-L118 — public sealed partial class Store
- LinkedAttempt · method · L89-L103 — internal LinkedMemberAttempt? LinkedAttempt(NativeLinkedMember pair)
- ReserveLinkedMember · method · L104-L117 — internal bool ReserveLinkedMember(NativeLinkedMember pair,NativePost[] observed,LinkedMemberAttempt proof,Action guard)=>Atomic(()=>
- NativeCreator · class · L120-L240 — public sealed partial class NativeCreator
- ReconcileLinkedMember · method · L123-L228 — async Task<string?> ReconcileLinkedMember(string database,Store db,NativeLinkedMember pair,CreatorDirectory batch,
- LinkedOrderVerified · method · L230-L239 — static bool LinkedOrderVerified(Store db,NativeLinkedMember pair,CreatorDirectory batch,DirectorySeason season,
