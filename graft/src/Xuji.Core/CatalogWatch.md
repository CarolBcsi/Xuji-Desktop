# src/Xuji.Core/CatalogWatch.cs

- CatalogWatch · class · L5-L6 — public sealed record CatalogWatch(long Id,string Site,string Folder,int Interval,long Generation,string State,
- Store · class · L8-L224 — public sealed partial class Store
- CatalogClaim · class · L9-L10 — sealed record CatalogClaim(long Id,string Site,string Folder,int Interval,long Generation,int Failures,
- InitCatalogWatches · method · L11-L20 — void InitCatalogWatches()=>Exec("""
- CatalogAllowed · method · L21-L22 — bool CatalogAllowed()=>Control().Intent=="simulation"&&Dispatch().Receive&&
- CatalogTime · method · L23-L23 — static DateTimeOffset? CatalogTime(long ms)=>ms<=0?null:DateTimeOffset.FromUnixTimeMilliseconds(ms);
- CatalogWatches · method · L24-L41 — public List<CatalogWatch> CatalogWatches()
- WatchCatalog · method · L42-L66 — public CatalogWatch WatchCatalog(string folder,string site,int intervalSeconds,long? expectedGeneration=null)
- StopCatalog · method · L67-L77 — public bool StopCatalog(long id)
- RetryCatalog · method · L78-L91 — public bool RetryCatalog(long id)
- ClaimCatalog · method · L92-L116 — CatalogClaim? ClaimCatalog(DateTimeOffset now,long? expectedGeneration)
- OwnCatalog · method · L117-L120 — bool OwnCatalog(CatalogClaim claim)
- CatalogFailure · method · L121-L131 — void CatalogFailure(CatalogClaim claim,DateTimeOffset now,string note,bool partial=false,DateTimeOffset? hold=null)
- PollCatalog · method · L132-L132 — public bool PollCatalog(CancellationToken token,long? expectedGeneration=null)=>PollCatalogAt(DateTimeOffset.UtcNow,CatalogProbe.Read,token,expectedGeneration);
- PollCatalogAt · method · L133-L223 — internal bool PollCatalogAt(DateTimeOffset now,Func<string,string,DateTimeOffset,CancellationToken,CatalogSnapshot> read,CancellationToken token=default,long? expectedGeneration=null)
