namespace Xuji.Core;
public sealed record RecoveryState(string Attempt,int Failures,DateTimeOffset NextCheck,string Reason);
public sealed partial class Store {
 void InitRecovery()=>Exec("CREATE TABLE IF NOT EXISTS recovery_schedule(attempt TEXT PRIMARY KEY,failures INTEGER NOT NULL,next_check INTEGER NOT NULL,reason TEXT NOT NULL);");
 public RecoveryState? RecoveryStatus(string attempt){InitRecovery();using var c=Cmd("SELECT failures,next_check,reason FROM recovery_schedule WHERE attempt=$0",attempt);using var r=c.ExecuteReader();return r.Read()?new(attempt,r.GetInt32(0),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),r.GetString(2)):null;}
 public List<SubmissionRow> RecoveryCandidates(DateTimeOffset now){
  InitRecovery();if(Control().Intent!="simulation")return [];
  var due=new Dictionary<string,long>();using(var c=Cmd("SELECT attempt,next_check FROM recovery_schedule"))using(var r=c.ExecuteReader())while(r.Read())due[r.GetString(0)]=r.GetInt64(1);
  return Submissions().Where(x=>x.State is "intent" or "unknown").Where(x=>!due.TryGetValue(x.Attempt,out var next)||next<=now.ToUnixTimeMilliseconds()).OrderBy(x=>due.GetValueOrDefault(x.Attempt)).ThenBy(x=>x.Attempt,StringComparer.Ordinal).ToList();
 }
 public void DeferRecovery(string attempt,DateTimeOffset now,string reason,long? expectedGeneration=null){
  if(string.IsNullOrWhiteSpace(reason)||reason.Length>200)throw new ArgumentException("回账原因须为短错误码");
  InitRecovery();InitSubmissions();Atomic(()=>{
   if(expectedGeneration is {} g&&Control()!=("simulation",g))return false;
   using(var c=Cmd("SELECT state FROM offline_submissions WHERE attempt=$0",attempt)){var state=c.ExecuteScalar() as string;if(state is not ("intent" or "unknown"))return false;}
   int failures;using(var c=Cmd("SELECT failures FROM recovery_schedule WHERE attempt=$0",attempt))failures=Convert.ToInt32(c.ExecuteScalar()??0);
   failures=Math.Min(30,failures+1);var next=now.AddSeconds(Math.Min(900,30*Math.Pow(2,Math.Min(failures-1,5))));
   Exec("INSERT INTO recovery_schedule VALUES($0,$1,$2,$3) ON CONFLICT(attempt) DO UPDATE SET failures=excluded.failures,next_check=excluded.next_check,reason=excluded.reason",attempt,failures,next.ToUnixTimeMilliseconds(),reason);
   Event("OFFLINE_RECOVERY_DEFERRED",attempt+" reason="+reason+" next="+next.ToString("O"));return true;
  });
 }
}
