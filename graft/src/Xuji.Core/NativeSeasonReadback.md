# src/Xuji.Core/NativeSeasonReadback.cs

- SeasonResult · class · L5-L5 — internal sealed record SeasonResult(long Id,string Title,string Summary,string Cover);
- Store · class · L7-L36 — public sealed partial class Store
- RecordSeasonResult · method · L10-L26 — internal void RecordSeasonResult(long uid,SeasonCandidate candidate,SeasonResult result)=>Atomic(()=>
- PendingSeasonResult · method · L27-L35 — internal SeasonResult? PendingSeasonResult(long uid,SeasonCandidate candidate)
- NativeCreator · class · L38-L63 — public sealed partial class NativeCreator
- CoverLeaf · method · L39-L39 — internal static string CoverLeaf(string cover)=>cover.Split('?')[0].Split('/').Last();
- ConfirmCreatedAsync · method · L42-L62 — async Task ConfirmCreatedAsync(SeasonResult target,Action guard,CancellationToken ct,bool requireOpen=false)
