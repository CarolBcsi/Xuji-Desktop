# src/Xuji.Core/SubmissionCoordinator.cs

- ISubmissionAdapter · interface · L5-L8 — public interface ISubmissionAdapter
- Submit · method · L6-L6 — Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation);
- Find · method · L7-L7 — Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation);
- SubmissionCoordinator · class · L9-L76 — public sealed class SubmissionCoordinator(Store store,ISubmissionAdapter platform,TimeProvider? clock=null)
- Bound · method · L12-L15 — static bool Bound(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
- IsExactReceipt · method · L16-L19 — public static bool IsExactReceipt(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
- Execute · method · L20-L24 — public async Task<SubmissionRow> Execute(string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation=default)
- ExecuteOwned · method · L25-L75 — private async Task<SubmissionRow> ExecuteOwned(LeaseToken lease,string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation)
- Store · class · L78-L115 — public sealed partial class Store
- RequireSubmissionLease · method · L79-L86 — void RequireSubmissionLease(LeaseToken lease,string attempt,DateTimeOffset now)
- CrossSubmissionBoundary · method · L87-L114 — internal void CrossSubmissionBoundary(string attempt,LeaseToken lease,DateTimeOffset now,string kind)
