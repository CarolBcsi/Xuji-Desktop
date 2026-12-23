# src/Xuji.Core/CollectionReview.cs

- ArchiveItem · class · L5-L5 — public sealed record ArchiveItem(long Aid,string Bvid,int Episode,string State);
- CollectionSnapshot · class · L6-L8 — public sealed record CollectionSnapshot(string Account,string Show,int Season,string Collection,
- MembershipPreview · class · L9-L9 — public sealed record MembershipPreview(int Episode,long? Aid,string Status,int? Current,int? Proposed);
- CollectionPlan · class · L10-L10 — public sealed record CollectionPlan(bool Verified,string Reason,long[] Order,MembershipPreview[] Rows);
- CollectionReview · class · L11-L58 — public static class CollectionReview
- Analyze · method · L12-L48 — public static CollectionPlan Analyze(CollectionSnapshot source,DateTimeOffset now)
- Confirm · method · L49-L57 — public static bool Confirm(CollectionSnapshot before,CollectionSnapshot after,DateTimeOffset now)
