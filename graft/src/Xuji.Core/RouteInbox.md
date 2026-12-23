# src/Xuji.Core/RouteInbox.cs

- Store · class · L4-L91 — public sealed partial class Store
- InitRouteProof · method · L6-L10 — void InitRouteProof()=>Exec("""
- WatchSourceInbox · method · L11-L29 — public long[] WatchSourceInbox(SourceRoute[] routes,string folder,string tail,bool bind,long generation)
- RecordInboxRoutes · method · L30-L39 — void RecordInboxRoutes(long[] ids,SourceRoute[] selected,bool bind)
- CheckedShelfFile · method · L40-L40 — static string CheckedShelfFile(string file)=>ShelfFiles.Sample(Path.GetDirectoryName(file)??"",Path.GetFileName(file));
- SameOrigin · method · L41-L42 — static bool SameOrigin(SourceRoute prior,SourceRoute current)=>
- ReadRoute · method · L43-L49 — SourceRoute? ReadRoute(long id,bool intake)
- ValidOrigin · method · L50-L60 — bool ValidOrigin(SourceRoute proof,string show,int season,int episode,bool handedOff=false)
- CheckWatchedRoute · method · L61-L77 — void CheckWatchedRoute(InboxItem item,long? handoff=null)
- OriginHold · method · L78-L90 — string? OriginHold(IntakeJob job)
