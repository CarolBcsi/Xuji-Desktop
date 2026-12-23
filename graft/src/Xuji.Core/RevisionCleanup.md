# src/Xuji.Core/RevisionCleanup.cs

- RevisionListing · class · L7-L7 — public sealed record RevisionListing(SubmissionRow Receipt,string Title,bool Public,int? Position);
- RevisionCleanupQuote · class · L8-L13 — public sealed record RevisionCleanupQuote(long RevisionId,long Generation,long Reviewed,RevisionListing Old,
- Label · variable · L10-L12 — public string Label=>$"{Old.Receipt.Show} S{Old.Receipt.Season}E{Old.Receipt.Episode} · 排序 {New.Position}\n"+
- RevisionCleanupTask · class · L14-L16 — public sealed record RevisionCleanupTask(string Ticket,RevisionCleanupQuote Quote,string State,string Note)
- Label · variable · L15-L15 — public string Label=>$"{Quote.Old.Receipt.Bvid} → {Quote.New.Receipt.Bvid} · {State} · {Note}";
- Store · class · L17-L208 — public sealed partial class Store
- InitReplacementDemo · method · L18-L23 — void InitReplacementDemo()=>Exec("""
- DemoListing · method · L24-L36 — List<RevisionListing> DemoListing()
- ReplacementDemo · method · L37-L41 — Store ReplacementDemo()
- CleanupIdentity · method · L42-L70 — (SubmissionRow Replacement,long Reviewed) CleanupIdentity(Store remote,RevisionRow row,bool writing)
- SameCatalogue · method · L71-L71 — static bool SameCatalogue(SubmissionRow a,SubmissionRow b)=>(a.Account,a.Show,a.Season)==(b.Account,b.Show,b.Season);
- StageCleanupDemo · method · L73-L95 — public void StageCleanupDemo(RevisionRow row,string oldTitle,string newTitle)=>Atomic(()=>
- CatalogueHash · method · L96-L97 — static string CatalogueHash(IEnumerable<RevisionListing> lines)=>
- CheckReplacement · method · L98-L132 — RevisionCleanupQuote CheckReplacement(Store remote,RevisionRow row,RevisionCleanupTask? readback=null)
- PreviewCleanup · method · L133-L140 — public RevisionCleanupQuote PreviewCleanup(RevisionRow row)
- CleanupTasks · method · L141-L148 — public List<RevisionCleanupTask> CleanupTasks()
- ApplyCleanup · method · L151-L190 — public RevisionCleanupTask ApplyCleanup(RevisionCleanupQuote quote,bool authorized,bool deleteFirst=false)
- RecheckCleanup · method · L191-L207 — public RevisionCleanupTask RecheckCleanup(string ticket)=>Atomic(()=>
