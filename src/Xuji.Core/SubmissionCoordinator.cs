namespace Xuji.Core;

// The only delivery boundary. The shipped worker binds a durable offline adapter.
// An unresolved intent can invoke Find only, even after an abrupt process exit.
public interface ISubmissionAdapter {
 Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation);
 Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation);
}
public sealed class SubmissionCoordinator(Store store,ISubmissionAdapter platform,TimeProvider? clock=null){
 readonly TimeProvider time=clock??TimeProvider.System;

 static bool Bound(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
    receipt!=null&&!string.IsNullOrWhiteSpace(account)&&!string.IsNullOrWhiteSpace(attempt)&&
    receipt.Account==account&&receipt.Attempt==attempt&&intentAt is {} sent&&sent>=DateTimeOffset.UnixEpoch&&
    receipt.Completed>=sent&&receipt.Completed<=now&&receipt.Completed.UtcDateTime.Year<9999;
 public static bool IsExactReceipt(OfflineReceipt? receipt,string account,string attempt,DateTimeOffset? intentAt,DateTimeOffset now)=>
    receipt is {Code:0,Aid:>0 and <=9007199254740991,Bvid:{Length:12}}&&
    Bound(receipt,account,attempt,intentAt,now)&&receipt.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
    receipt.Bvid.All(char.IsAsciiLetterOrDigit);
 public async Task<SubmissionRow> Execute(string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation=default){
  cancellation.ThrowIfCancellationRequested();
  var lease=store.TryAcquireLease("offline-upload:"+account,Guid.NewGuid().ToString("N"),time.GetUtcNow(),TimeSpan.FromMinutes(5))??throw new InvalidOperationException("账号上传页忙或全局已停止");
  try{return await ExecuteOwned(lease,account,show,season,episode,version,generation,cancellation);}finally{store.ReleaseLease(lease);}
 }
 private async Task<SubmissionRow> ExecuteOwned(LeaseToken lease,string account,string show,int season,int episode,string version,long generation,CancellationToken cancellation){
  cancellation.ThrowIfCancellationRequested();
  var intent=store.BeginOfflineSubmission(account,show,season,episode,version,generation);
  SubmissionRow Read()=>store.Submissions().Single(x=>x.Attempt==intent.Attempt);
  var row=Read();if(row.State is "accepted" or "throttled" or "rejected")return row;
  bool awaitingPlatform=false;
  try{
   cancellation.ThrowIfCancellationRequested();
   var sent=store.SubmissionIntentAt(intent.Attempt);
   if(sent==null||sent<DateTimeOffset.UnixEpoch||sent>time.GetUtcNow()){
    store.MarkSubmissionUnknown(intent.Attempt);
    return Read();
   }
   OfflineReceipt? receipt;
   var returned="SUBMISSION_RESPONSE";
   if(intent.Created){
    if(store.Control()!=("simulation",generation))throw new OperationCanceledException("提交前已停止");
    store.CrossSubmissionBoundary(intent.Attempt,lease,time.GetUtcNow(),"SUBMISSION_SEND_BOUNDARY");
    cancellation.ThrowIfCancellationRequested();
    awaitingPlatform=true;
    receipt=await platform.Submit(account,intent.Attempt,cancellation);
   }else{
    awaitingPlatform=true;
    if(store.Control()!=("simulation",generation))throw new OperationCanceledException("回查前已停止");
    store.CrossSubmissionBoundary(intent.Attempt,lease,time.GetUtcNow(),"SUBMISSION_LOOKUP");
    cancellation.ThrowIfCancellationRequested();
    var found=await platform.Find(account,intent.Attempt,cancellation);
    // Never narrow a mixed/duplicate response into one apparent hit.
    receipt=found is [var single]?single:null;
    returned=found switch{[]=>"SUBMISSION_QUERY_EMPTY",{Length:>1}=>"SUBMISSION_QUERY_AMBIGUOUS",_=>"SUBMISSION_QUERY_RETURNED"};
   }
   if(cancellation.IsCancellationRequested||store.Control()!=("simulation",generation)){store.MarkSubmissionUnknown(intent.Attempt);return Read();}
   var now=time.GetUtcNow();
   store.CrossSubmissionBoundary(intent.Attempt,lease,now,returned);
   if(receipt!=null&&IsExactReceipt(receipt,account,intent.Attempt,sent,now))
    store.AcceptOfflineReceipt(intent.Attempt,receipt.Aid,receipt.Bvid,receipt.Completed,generation,lease,now);
   else if(intent.Created&&receipt is {Code:not 0,Aid:0,Bvid:""}&&Bound(receipt,account,intent.Attempt,sent,now))
    store.RecordOfflineRefusal(intent.Attempt,receipt.Code,generation,lease,now);
   else store.MarkSubmissionUnknown(intent.Attempt);
  }catch(OperationCanceledException){
   store.MarkSubmissionUnknown(intent.Attempt);
   if(!awaitingPlatform||cancellation.IsCancellationRequested)throw;
  }catch(Exception e)when(e is IOException or InvalidDataException or FormatException or System.Text.Json.JsonException
      or ArgumentException or OverflowException or TimeoutException or InvalidOperationException
      or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){
   // Receipt/account indexes enforce uniqueness inside AcceptOfflineReceipt's transaction.
   // After a conflict, retain the competing receipt and recover this intent by lookup only.
   store.MarkSubmissionUnknown(intent.Attempt);
  }
  return Read();
 }
}

public sealed partial class Store {
 void RequireSubmissionLease(LeaseToken lease,string attempt,DateTimeOffset now){
    using var c=Cmd("""
        SELECT 1 FROM leases AS l JOIN offline_submissions AS s ON l.resource='offline-upload:'||s.account
        WHERE s.attempt=$0 AND l.owner=$1 AND l.fence=$2 AND l.generation=$3 AND l.expires>$4 AND l.resource=$5
        """,attempt,lease.Owner,lease.Fence,lease.Generation,now.ToUnixTimeMilliseconds(),lease.Resource);
    if(Control()!=("simulation",lease.Generation)||c.ExecuteScalar()==null)
        throw new InvalidOperationException("提交租约失效，仅允许新持有者回查。");
 }
 internal void CrossSubmissionBoundary(string attempt,LeaseToken lease,DateTimeOffset now,string kind){
    Atomic(()=>{
        RequireSubmissionLease(lease,attempt,now);
        using var read=Cmd("SELECT state FROM offline_submissions WHERE attempt=$0",attempt);
        var state=read.ExecuteScalar() as string;
        if(state is not ("intent" or "unknown")||kind=="SUBMISSION_SEND_BOUNDARY"&&state!="intent")
            throw new InvalidOperationException("尝试状态变化，请重新核实。");
        if(kind=="SUBMISSION_SEND_BOUNDARY"){
            // Verify the immutable intent and current permissions in the same write transaction
            // as the last durable marker before invoking an adapter.
            using var task=Cmd("SELECT account,show_id,season,episode FROM offline_submissions WHERE attempt=$0 AND generation=$1",attempt,lease.Generation);
            string account,show;int season,episode;
            using(var r=task.ExecuteReader()){
                if(!r.Read())throw new OperationCanceledException("原代次已退出");
                account=r.GetString(0);show=r.GetString(1);season=r.GetInt32(2);episode=r.GetInt32(3);
            }
            var permission=Shows().Single(x=>x.Id==show);
            if(!new Permissions(permission.Tracking,permission.Download,permission.Upload).CanUpload||
                MigrationExcluded(show)||IsReviewBlocked(show,season,episode)||!CanRunScope("upload",show)||
                !Dispatch().Upload||QuotaFor(account)!=null||account==SampleAccount&&IsTransferOnly())
                throw new OperationCanceledException("提交前暂停、权限或额度发生变化");
            using var prior=Cmd("SELECT 1 FROM events WHERE kind=$0 AND detail=$1 LIMIT 1",kind,attempt);
            if(prior.ExecuteScalar()!=null)throw new InvalidOperationException("该尝试已触发提交边界，禁止再次发送。");
        }
        Event(kind,attempt);
        return true;
    });
 }
}
