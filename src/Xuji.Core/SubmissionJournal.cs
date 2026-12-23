namespace Xuji.Core;
public sealed record SubmissionRow(string Attempt,string Account,string Show,int Season,int Episode,string Version,string State,long Aid,string Bvid,string AcceptedDay);
public sealed partial class Store {
 void InitSubmissions()=>Exec("CREATE TABLE IF NOT EXISTS offline_submissions(attempt TEXT PRIMARY KEY, account TEXT NOT NULL, show_id TEXT NOT NULL, season INTEGER NOT NULL, episode INTEGER NOT NULL, version TEXT NOT NULL, state TEXT NOT NULL, generation INTEGER NOT NULL, aid INTEGER NOT NULL DEFAULT 0, bvid TEXT NOT NULL DEFAULT '', accepted_at TEXT NOT NULL DEFAULT '', accepted_day TEXT NOT NULL DEFAULT '', UNIQUE(account,show_id,season,episode,version)); CREATE UNIQUE INDEX IF NOT EXISTS offline_receipt_aid ON offline_submissions(account,aid) WHERE aid>0; CREATE UNIQUE INDEX IF NOT EXISTS offline_receipt_bvid ON offline_submissions(account,bvid) WHERE bvid<>'';");
 public DateTimeOffset? SubmissionIntentAt(string attempt){
  using var c=Cmd("SELECT at FROM events WHERE kind='OFFLINE_SUBMISSION_INTENT' AND detail=$0 ORDER BY id DESC LIMIT 1",attempt);
  return c.ExecuteScalar() is string at&&DateTimeOffset.TryParseExact(at,"O",System.Globalization.CultureInfo.InvariantCulture,
    System.Globalization.DateTimeStyles.None,out var stamp)?stamp:null;
 }
 public (string Attempt,bool Created) BeginOfflineSubmission(string account,string show,int season,int episode,string version,long generation){
  if(string.IsNullOrWhiteSpace(account)||string.IsNullOrWhiteSpace(version)||season<1||episode<1)throw new ArgumentException("内容身份不完整");
  InitSubmissions();return Atomic(()=>{
   var control=Control();if(control.Intent!="simulation"||control.Generation!=generation)throw new InvalidOperationException("已停止或代次过期");
   using var existing=Cmd("SELECT attempt FROM offline_submissions WHERE account=$0 AND show_id=$1 AND season=$2 AND episode=$3 AND version=$4",account,show,season,episode,version);
   var prior=existing.ExecuteScalar() as string;
   if(prior!=null){
    using var state=Cmd("SELECT state FROM offline_submissions WHERE attempt=$0",prior);
    if(state.ExecuteScalar() as string!="retry_ready")return(prior,false);
   }
   using var uncertain=Cmd("""
      SELECT 1 FROM offline_submissions WHERE account=$0 AND show_id=$1 AND season=$2 AND episode=$3
      AND version<>$4 AND state IN ('intent','unknown','throttled','retry_ready') LIMIT 1
      """,account,show,season,episode,version);
   if(uncertain.ExecuteScalar()!=null)throw new InvalidOperationException("同集已有待确认意图或暂缓版本，先核对原尝试。");
   GuardRevisionIntent(account,show,season,episode,version,generation);
   if(MigrationExcluded(show))throw new InvalidOperationException("迁移排除待人工核实。");
   if(IsReviewBlocked(show,season,episode))throw new InvalidOperationException("审核已剔除");
   var row=Shows().Single(x=>x.Id==show);if(!new Permissions(row.Tracking,row.Download,row.Upload).CanUpload)throw new InvalidOperationException("未满足三开权限");
   if(!Dispatch().Upload)throw new InvalidOperationException("当前模式不允许新增投稿");
   if(account==SampleAccount&&IsTransferOnly())throw new InvalidOperationException("暂缓新模拟提交");
   if(QuotaFor(account)!=null)throw new InvalidOperationException("账号限额待核验");
   if(!CanRunScope("upload",show))throw new InvalidOperationException("上传或单番已暂停");
   var attempt=Guid.NewGuid().ToString("N");
   if(prior!=null){
    Exec("UPDATE offline_submissions SET attempt=$0,state='intent',generation=$1 WHERE attempt=$2 AND state='retry_ready'",attempt,generation,prior);
    Event("OFFLINE_RETRY_INTENT",prior+" → "+attempt);
   }else Exec("INSERT INTO offline_submissions(attempt,account,show_id,season,episode,version,state,generation) VALUES($0,$1,$2,$3,$4,$5,'intent',$6)",attempt,account,show,season,episode,version,generation);
   Event("OFFLINE_SUBMISSION_INTENT",attempt);return(attempt,true);
  });
 }
 public List<SubmissionRow> Submissions(){InitSubmissions();var rows=new List<SubmissionRow>();using var c=Cmd("SELECT attempt,account,show_id,season,episode,version,state,aid,bvid,accepted_day FROM offline_submissions ORDER BY rowid");using var r=c.ExecuteReader();while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetString(5),r.GetString(6),r.GetInt64(7),r.GetString(8),r.GetString(9)));return rows;}
 public void MarkSubmissionUnknown(string attempt){InitSubmissions();Atomic(()=>{using var c=Cmd("UPDATE offline_submissions SET state='unknown' WHERE attempt=$0 AND state='intent'",attempt);if(c.ExecuteNonQuery()==1)Event("OFFLINE_SUBMISSION_UNKNOWN",attempt);return true;});}
 public void AcceptOfflineReceipt(string attempt,long aid,string bvid,DateTimeOffset completed,long? expectedGeneration=null)=>
  AcceptOfflineReceipt(attempt,aid,bvid,completed,expectedGeneration,null,null);
 internal void AcceptOfflineReceipt(string attempt,long aid,string bvid,DateTimeOffset completed,long? expectedGeneration,LeaseToken? lease,DateTimeOffset? checkedAt){
  if(completed.Year is <1970 or >=9999||aid<=0||aid>9007199254740991||!System.Text.RegularExpressions.Regex.IsMatch(bvid??"",@"\ABV[0-9A-Za-z]{10}\z"))throw new ArgumentException("受理回执缺少有效平台ID");
  InitSubmissions();Atomic(()=>{
   if(expectedGeneration is {} g&&Control()!=("simulation",g))throw new InvalidOperationException("已停止或回执代次过期");
   if(lease!=null)RequireSubmissionLease(lease,attempt,checkedAt??DateTimeOffset.UtcNow);
   using var c=Cmd("SELECT state,aid,bvid,accepted_at FROM offline_submissions WHERE attempt=$0",attempt);string state,oldBvid,oldAt;long oldAid;
   using(var r=c.ExecuteReader()){if(!r.Read())throw new InvalidOperationException("找不到提交意图");state=r.GetString(0);oldAid=r.GetInt64(1);oldBvid=r.GetString(2);oldAt=r.GetString(3);}
   var at=completed.ToUniversalTime().ToString("O");
   if(state=="accepted"){if(oldAid!=aid||oldBvid!=bvid||oldAt!=at)throw new InvalidOperationException("回执冲突，保留原记录");return false;}
   if(state is not ("intent" or "unknown"))throw new InvalidOperationException("受理状态与已保存的拒绝证据冲突");
   var day=completed.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
   Exec("UPDATE offline_submissions SET state='accepted',aid=$0,bvid=$1,accepted_at=$2,accepted_day=$3 WHERE attempt=$4",aid,bvid!,at,day,attempt);Event("OFFLINE_SUBMISSION_ACCEPTED",attempt);return true;
  });
 }
}

