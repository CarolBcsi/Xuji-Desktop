# src/Xuji.Core/FsdmArrival.cs

- Store · class · L5-L96 — public sealed partial class Store
- FsdmPlan · class · L8-L8 — sealed record FsdmPlan(SourceRoute Route,SourceCandidate Hit,int Line,ArrivalTicket Ticket,string Stamp);
- FsdmAvailable · method · L10-L18 — bool FsdmAvailable(SourceCandidate hit)
- PlanFsdm · method · L19-L35 — FsdmPlan? PlanFsdm(SourceRoute route,SourceCandidate hit,DiscoveryEpisode gap,DispatchSettings mode)
- FsdmEdition · method · L37-L51 — static EditionMark FsdmEdition(SourceRoute route,FsdmDirect media)
- UsedFsdmAddress · method · L52-L56 — bool UsedFsdmAddress(string mp4)
- CurrentFsdmChoice · method · L57-L64 — bool CurrentFsdmChoice(AutoFeedRoute choice)
- ResolveFsdmArrival · method · L65-L73 — async Task<AutoFeedRoute> ResolveFsdmArrival(FsdmPlan plan,CancellationToken token,HttpMessageHandler? transport=null)
- SaveFsdmReceipt · method · L75-L83 — void SaveFsdmReceipt(long id,SourceRoute route,FsdmDirect media)
- FsdmReceipt · method · L84-L95 — string? FsdmReceipt(IntakeJob job,SourceRoute route)
