namespace Xuji.Core;
public sealed record QuotaHold(string Account,int Code,int Failures,DateTimeOffset Due,string Token);
public sealed partial class Store {
    void InitQuota()=>Exec("""
      CREATE TABLE IF NOT EXISTS offline_hold(account TEXT PRIMARY KEY,code INTEGER NOT NULL,failures INTEGER NOT NULL,due INTEGER NOT NULL,token TEXT NOT NULL);
      CREATE TABLE IF NOT EXISTS refusal_history(attempt TEXT PRIMARY KEY,account TEXT NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,version TEXT NOT NULL,code INTEGER NOT NULL,at INTEGER NOT NULL);
      """);
    public QuotaHold? QuotaFor(string account){
        InitQuota();
        using var c=Cmd("SELECT code,failures,due,token FROM offline_hold WHERE account=$0",account);
        using var r=c.ExecuteReader();
        return r.Read()?new(account,r.GetInt32(0),r.GetInt32(1),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),r.GetString(3)):null;
    }
    void HoldQuota(string account,int code,DateTimeOffset now){
        var failures=(QuotaFor(account)?.Failures??0)+1;
        int[] minutes=[5,15,30,60,120];
        var due=now.AddMinutes(minutes[Math.Min(failures-1,minutes.Length-1)]);
        Exec("INSERT OR REPLACE INTO offline_hold VALUES($0,$1,$2,$3,$4)",account,code,failures,due.ToUnixTimeMilliseconds(),Guid.NewGuid().ToString("N"));
        Event("OFFLINE_QUOTA_HOLD",$"submit code={code} failures={failures} due={due:O}");
    }
    void RefusalEvidence(string attempt,int code){
        InitQuota();
        Exec("""
          INSERT INTO refusal_history SELECT attempt,account,show_id,season,episode,version,$0,$1
          FROM offline_submissions WHERE attempt=$2
          """,code,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),attempt);
        using var c=Cmd("SELECT account FROM refusal_history WHERE attempt=$0",attempt);
        HoldQuota((string)c.ExecuteScalar()!,code,DateTimeOffset.UtcNow);
    }
    public bool CheckQuota(string account,DateTimeOffset now,Func<int?> probe,long? expectedGeneration=null){
        var control=Control();var gate=QuotaFor(account);
        if(gate==null||gate.Due>now||control.Intent!="simulation"||expectedGeneration!=null&&control.Generation!=expectedGeneration)return false;
        int? result;
        try{result=probe();}
        catch(Exception e) when(e is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){result=null;}
        return Atomic(()=>{
            if(Control()!=control||QuotaFor(account)!=gate)return false;
            if(result!=0){HoldQuota(account,result??gate.Code,now);return true;}
            Exec("DELETE FROM offline_hold WHERE account=$0 AND token=$1",account,gate.Token);
            Exec("""
              UPDATE offline_submissions SET state='retry_ready' WHERE account=$0 AND state='throttled'
              AND attempt IN (SELECT attempt FROM refusal_history WHERE account=$0)
              """,account);
            Event("OFFLINE_QUOTA_CONFIRMED","模拟平台校验通过，仅恢复有明确拒绝证据的队列");
            return true;
        });
    }
    public void SetSampleQuotaResponse(int code){
        if(code is not (0 or -702 or 137022))throw new ArgumentException("未知模拟响应");
        using var p=new Store(db.DataSource+".simulated-platform.db");
        p.InitQuotaFixture();
        p.Exec("INSERT OR REPLACE INTO fixture_quota VALUES($0,$1)",SampleAccount,code);
        Event("QUOTA_FIXTURE_CHANGED","模拟响应 "+code);
    }
    void InitQuotaFixture()=>Exec("CREATE TABLE IF NOT EXISTS fixture_quota(account TEXT PRIMARY KEY,code INTEGER NOT NULL)");
    internal int? FixtureQuota(string account){
        InitQuotaFixture();
        using var c=Cmd("SELECT code FROM fixture_quota WHERE account=$0",account);
        return c.ExecuteScalar() is long value?checked((int)value):null;
    }
    public void RequestSampleQuotaCheck()=>Atomic(()=>{
        if(Control().Intent!="simulation"||QuotaFor(SampleAccount)==null)throw new InvalidOperationException("须启动离线队列且存在限额记录");
        Exec("UPDATE offline_hold SET due=$0,token=$1 WHERE account=$2",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),Guid.NewGuid().ToString("N"),SampleAccount);
        Event("QUOTA_REQUEST","请求模拟校验，不直接解除限制");return true;
    });
    public bool CheckSampleQuota(long? expectedGeneration=null)=>CheckQuota(SampleAccount,DateTimeOffset.UtcNow,()=>{
        using var p=new Store(db.DataSource+".simulated-platform.db");
        return p.FixtureQuota(SampleAccount);
    },expectedGeneration);
    public string SampleQuotaSummary(){
        var q=QuotaFor(SampleAccount);
        return q==null?"本机模拟：未限制":"本机模拟：暂停新投稿 · 响应 "+q.Code+" · 连续 "+q.Failures+" 次 · 计划校验 "+q.Due.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }
}
