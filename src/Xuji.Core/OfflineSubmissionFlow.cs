namespace Xuji.Core;
public sealed record OfflineReceipt(string Account,string Attempt,int Code,long Aid,string Bvid,DateTimeOffset Completed);
// Deliberately no network methods or production adapter. Faults are explicit fixtures.
public interface IOfflinePlatform : ISubmissionAdapter {}
public sealed class MemoryPlatform : IOfflinePlatform {
 readonly Dictionary<(string,string),OfflineReceipt> receipts=[];
 public bool LoseNextResponse {get;set;}
 public bool LoseBeforeAccept {get;set;}
 public int NextCode {get;set;}
 public int SubmitCalls {get;private set;}
 public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation){
  cancellation.ThrowIfCancellationRequested();SubmitCalls++;
  if(LoseBeforeAccept)throw new IOException("模拟提交前网络中断");
  if(receipts.TryGetValue((account,attempt),out var old))return Task.FromResult(old);
  var aid=1000L+SubmitCalls;
  var receipt=new OfflineReceipt(account,attempt,NextCode,NextCode==0?aid:0,NextCode==0?"BV"+aid.ToString("D10"):"",DateTimeOffset.UtcNow);
  if(NextCode==0)receipts.Add((account,attempt),receipt);
  if(LoseNextResponse){LoseNextResponse=false;throw new IOException("模拟平台已受理但回执丢失");}
  return Task.FromResult(receipt);
 }
 public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();return Task.FromResult(receipts.TryGetValue((account,attempt),out var row)?new[]{row}:Array.Empty<OfflineReceipt>());}
}
public sealed class OfflineSubmissionFlow(Store store,IOfflinePlatform platform){
 readonly SubmissionCoordinator coordinator=new(store,platform);
 public static bool IsExactReceipt(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
    SubmissionCoordinator.IsExactReceipt(receipt,account,attempt,intentAt,now);
 public Task<SubmissionRow> Execute(string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation=default)=>
    coordinator.Execute(account,show,season,episode,version,generation,cancellation);
}
public sealed partial class Store {
 public void RecordOfflineRefusal(string attempt,int code,long? expectedGeneration=null)=>
  RecordOfflineRefusal(attempt,code,expectedGeneration,null,null);
 internal void RecordOfflineRefusal(string attempt,int code,long? expectedGeneration,LeaseToken? lease,DateTimeOffset? checkedAt){
  if(code==0)throw new ArgumentException("成功回执必须包含有效ID");
  InitSubmissions();Atomic(()=>{if(expectedGeneration is {} g&&Control()!=("simulation",g))throw new InvalidOperationException("已停止或回执代次过期");
   if(lease!=null)RequireSubmissionLease(lease,attempt,checkedAt??DateTimeOffset.UtcNow);
   using var cmd=Cmd("UPDATE offline_submissions SET state=$0 WHERE attempt=$1 AND state IN ('intent','unknown')",code is -702 or 137022?"throttled":"rejected",attempt);if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("尝试不存在或已终局");if(code is -702 or 137022){
   RefusalEvidence(attempt,code);
   // A late quota response is still evidence for this account, but cannot
   // turn a retired attempt back into a runnable task after a quick restore.
   if(MigrationTable("review_interrupted"))
    Exec("UPDATE offline_submissions SET state='rejected' WHERE attempt=$0 AND attempt IN (SELECT attempt FROM review_interrupted)",attempt);
  }
  Event("OFFLINE_SUBMISSION_REFUSED",attempt+" code="+code);return true;});
 }
}



