# src/Xuji.Core/CreatorFresh.cs

- CreatorFreshProof · class · L6-L34 — internal sealed record CreatorFreshProof(string Database, string ShowId, int Subject, int Season,
- Local · variable · L8-L8 — internal LocalQueueEntry? Local{get;init;}
- FormatTitle · method · L9-L12 — internal static string FormatTitle(string title,string caption)
- Matches · method · L13-L13 — internal bool Matches(CreatorQueueItem row)=>row with{Fresh=null,BatchGate=null}==Item;
- Verify · method · L14-L31 — internal bool Verify(CancellationToken token)
- Rejected · method · L32-L33 — internal static bool Rejected(Exception e)=>e is IOException or InvalidOperationException or InvalidDataException
- Store · class · L36-L109 — public sealed partial class Store
- FirstSeasonItem · method · L37-L53 — internal CreatorQueueItem? FirstSeasonItem(string showId,long uid,CancellationToken token,bool ascending=false)
- FreshProof · method · L55-L85 — internal CreatorFreshProof? FreshProof(IntakeJob job,ShowRow owner,CreatorQueueItem item)
- FeedCaption · method · L87-L108 — string? FeedCaption(IntakeJob job,SourceRoute route)
- CreatorAutoSnapshot · class · L111-L143 — public sealed partial record CreatorAutoSnapshot
- WithFresh · method · L112-L142 — public CreatorAutoSnapshot WithFresh(Store db)
