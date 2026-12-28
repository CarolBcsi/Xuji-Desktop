namespace Xuji.Core;
public sealed record PauseScope(string Scope,string Key,bool Paused);
public sealed partial class Store {
 internal bool ManualUploadPaused(){
    if(!MigrationTable("scope_pauses"))return false;
    using var q=Cmd("SELECT 1 FROM scope_pauses WHERE scope='upload' AND scope_key='' AND paused=1");
    return q.ExecuteScalar()!=null;
 }
 void InitPauses()=>Exec("CREATE TABLE IF NOT EXISTS scope_pauses(scope TEXT NOT NULL,scope_key TEXT NOT NULL,paused INTEGER NOT NULL,PRIMARY KEY(scope,scope_key));");
 static void ValidateScope(string scope,string key){if(scope is not ("upload" or "preparation" or "show"))throw new ArgumentException("未知暂停范围");if((scope=="show")==string.IsNullOrWhiteSpace(key))throw new ArgumentException("单番范围须指定ID，其他范围不带ID");}
 public List<PauseScope> Pauses(){InitPauses();var result=new List<PauseScope>();using var c=Cmd("SELECT scope,scope_key,paused FROM scope_pauses ORDER BY scope,scope_key");using var r=c.ExecuteReader();while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetBoolean(2)));return result;}
 public void SetScopePaused(string scope,string key,bool paused){ValidateScope(scope,key);InitPauses();Atomic(()=>{if(scope=="show"&&!Shows().Any(x=>x.Id==key))throw new ArgumentException("番ID不存在");Exec("INSERT INTO scope_pauses VALUES($0,$1,$2) ON CONFLICT(scope,scope_key) DO UPDATE SET paused=excluded.paused",scope,key,paused);Event("SCOPE_PAUSE",scope+":"+key+" paused="+paused);return true;});}
 public bool CanRunScope(string scope,string show){if(scope is not ("upload" or "preparation"))throw new ArgumentException("未知执行范围");InitPauses();if(Control().Intent!="simulation"||IsShowRemoved(show)||(show!=""&&IsReviewBlocked(show)))return false;using var c=Cmd("SELECT COUNT(*) FROM scope_pauses WHERE paused=1 AND ((scope=$0 AND scope_key='') OR (scope='show' AND scope_key=$1))",scope,show);return Convert.ToInt64(c.ExecuteScalar())==0;}
}

