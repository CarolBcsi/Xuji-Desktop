# src/Xuji.Core/OfflineSubmissionFlow.cs

- OfflineReceipt · class · L2-L2 — public sealed record OfflineReceipt(string Account,string Attempt,int Code,long Aid,string Bvid,DateTimeOffset Completed);
- IOfflinePlatform · interface · L4-L4 — public interface IOfflinePlatform : ISubmissionAdapter {}
- MemoryPlatform · class · L5-L22 — public sealed class MemoryPlatform : IOfflinePlatform
- LoseNextResponse · variable · L7-L7 — public bool LoseNextResponse {get;set;}
- LoseBeforeAccept · variable · L8-L8 — public bool LoseBeforeAccept {get;set;}
- NextCode · variable · L9-L9 — public int NextCode {get;set;}
- SubmitCalls · variable · L10-L10 — public int SubmitCalls {get;private set;}
- Submit · method · L11-L20 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation)
- Find · method · L21-L21 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();return Task.FromResult(receipts.TryGetValue((account,attempt),out var row)?new[]{row}:Array.Empty<OfflineReceipt>());}
- OfflineSubmissionFlow · class · L23-L29 — public sealed class OfflineSubmissionFlow(Store store,IOfflinePlatform platform)
- IsExactReceipt · method · L25-L26 — public static bool IsExactReceipt(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
- Execute · method · L27-L28 — public Task<SubmissionRow> Execute(string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation=default)=>
- Store · class · L30-L46 — public sealed partial class Store
- RecordOfflineRefusal · method · L31-L32 — public void RecordOfflineRefusal(string attempt,int code,long? expectedGeneration=null)=>
- RecordOfflineRefusal · method · L33-L45 — internal void RecordOfflineRefusal(string attempt,int code,long? expectedGeneration,LeaseToken? lease,DateTimeOffset? checkedAt)
