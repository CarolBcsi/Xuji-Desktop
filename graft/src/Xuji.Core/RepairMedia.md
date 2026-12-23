# src/Xuji.Core/RepairMedia.cs

- Store · class · L5-L71 — public sealed partial class Store
- RepairSource · method · L8-L8 — internal static bool RepairSource(string source)=>source is "FSDM" or "AniCh"||source==RiceFlowId;
- RepairLine · method · L9-L10 — bool RepairLine(SourceRoute route,string? line=null)=>RepairSource(route.Source)&&
- AcquireRepairRawAsync · method · L11-L70 — internal async Task<string> AcquireRepairRawAsync(string show,int subject,int season,int episode,
