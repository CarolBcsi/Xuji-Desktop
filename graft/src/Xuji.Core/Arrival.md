# src/Xuji.Core/Arrival.cs

- ArrivalTicket · class · L8-L8 — public sealed record ArrivalTicket(DiscoveryEpisode Gap,string Account,string Batch,long Revision,long Oldest,long Generation);
- Store · class · L9-L131 — public sealed partial class Store
- InitArrivalGuards · method · L10-L15 — void InitArrivalGuards()=>Exec("""
- RememberArrivalScopes · method · L16-L20 — void RememberArrivalScopes(string account,CapturePage? page,CaptureCollection? collection)
- InitArrivalScopes · method · L23-L41 — void InitArrivalScopes()
- ArrivalAccount · method · L42-L52 — string ArrivalAccount(string show,int season,string requested="")
- PossiblySame · method · L53-L55 — static bool PossiblySame(MigrationEntry row,string show,int episode)=>
- PriorArrival · method · L56-L65 — string? PriorArrival(string show,int season,int episode,long ownRender=0,bool localRepair=false)
- CheckArrival · method · L66-L70 — public ArrivalTicket CheckArrival(DiscoveryEpisode gap,string account="")
- VerifyArrival · method · L71-L85 — ArrivalTicket VerifyArrival(DiscoveryEpisode gap,string account)
- ArrivalFresh · method · L86-L90 — bool ArrivalFresh(ArrivalTicket t)
- ReadArrival · method · L91-L95 — ArrivalTicket? ReadArrival(long id,bool watch=false)
- ArrivalHold · method · L96-L109 — string? ArrivalHold(IntakeJob job)
- IntakeReason · method · L110-L113 — public string IntakeReason(long id)
- RecheckArrival · method · L114-L130 — public void RecheckArrival(long id)
