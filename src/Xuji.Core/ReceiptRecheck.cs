namespace Xuji.Core;

public sealed record ReceiptWork(string Attempt,string Account,string Show,int Season,int Episode,
    bool Accepted,int Failures,DateTimeOffset? NextCheck,string Reason){
    public string Kind=>Accepted?"已受理 · 待回读":"结果未知 · 待回账";
    public string Part=>$"S{Season} · 第 {Episode} 集";
    public string Next=>NextCheck?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"下次运行时";
    public string Detail=>Reason switch{
        "READ_IO" or "PLATFORM_READ_FAILED"=>"读取异常，保留原回执",
        "EMPTY"=>"未找到对应稿件，不重投",
        "DUPLICATE"=>"多条结果，未唯一匹配",
        "MISMATCH"=>"身份、时间或双 ID 不一致",
        "NO_EXACT_RECEIPT"=>"缺少唯一有效回执",
        "STOP_OR_PERMISSION_CHANGED"=>"已停止或权限变化",
        "PRECONDITION_OR_LEASE_BLOCKED"=>"等待账号占用释放",
        "USER_CHECK"=>"已请求只读复查",
        ""=>"等待首次查证",_=>"缺少有效证据，等待复查"
    };
}
public sealed partial class Store {
    void InitRecheck()=>Exec("""
        CREATE TABLE IF NOT EXISTS receipt_recheck(
          attempt TEXT PRIMARY KEY, failures INTEGER NOT NULL,due INTEGER NOT NULL, reason TEXT NOT NULL);
        """);
    Dictionary<string,RecoveryState> PendingReadbacks(){
        InitRecheck();
        var rows=new Dictionary<string,RecoveryState>();
        using var c=Cmd("SELECT attempt,failures,due,reason FROM receipt_recheck");
        using var r=c.ExecuteReader();
        while(r.Read())rows.Add(r.GetString(0),new(r.GetString(0),r.GetInt32(1),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),r.GetString(3)));
        return rows;
    }
    public List<ReceiptWork> PendingReceipts(){
        InitRecovery();InitDeliveries();InitSubmissions();InitRecheck();
        using var c=Cmd("""
            SELECT s.attempt,s.account,s.show_id,s.season,s.episode,s.state,
                   CASE WHEN s.state='accepted' THEN a.failures ELSE b.failures END,
                   CASE WHEN s.state='accepted' THEN a.due ELSE b.next_check END,
                   CASE WHEN s.state='accepted' THEN a.reason ELSE b.reason END
            FROM offline_submissions s
            LEFT JOIN receipt_recheck a ON a.attempt=s.attempt
            LEFT JOIN recovery_schedule b ON b.attempt=s.attempt
            WHERE s.state IN ('unknown','intent') OR (s.state='accepted' AND s.account=$0 AND EXISTS(
                SELECT 1 FROM sample_delivery d WHERE d.show_id=s.show_id AND d.season=s.season
                AND d.episode=s.episode AND d.digest=s.version AND d.result=''))
            ORDER BY 8,s.rowid
            """,SampleAccount);
        using var r=c.ExecuteReader();
        var rows=new List<ReceiptWork>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetString(5)=="accepted",
            r.IsDBNull(6)?0:r.GetInt32(6),r.IsDBNull(7)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)),r.IsDBNull(8)?"":r.GetString(8)));
        return rows;
    }
    public bool RequestReceiptCheck(ReceiptWork selection,long generation){
        return Atomic(()=>{
            if(Control()!=("simulation",generation)||!PendingReceipts().Contains(selection))return false;
            var now=DateTimeOffset.UtcNow;
            if(selection.NextCheck==null||selection.NextCheck<=now)return false;
            var table=selection.Accepted?"receipt_recheck":"recovery_schedule";
            var field=selection.Accepted?"due":"next_check";
            Exec($"UPDATE {table} SET {field}=$0,reason='USER_CHECK' WHERE attempt=$1",now.ToUnixTimeMilliseconds(),selection.Attempt);
            Event("OFFLINE_RECEIPT_CHECK_REQUEST",selection.Attempt);return true;
        });
    }
    async Task ReadBackOnly(IOfflinePlatform platform,Delivery delivery,SubmissionRow row,long generation,CancellationToken token){
        var now=DateTimeOffset.UtcNow;
        if(Control()!=("simulation",generation)||PendingReadbacks().GetValueOrDefault(row.Attempt)?.NextCheck>now)return;
        string reason;
        try{
            var found=await platform.Find(row.Account,row.Attempt,token);
            if(found==null||found.Length==0)reason="EMPTY";
            else if(found.Length!=1)reason="DUPLICATE";
            else{
                var actual=found[0];
                using var stamp=Cmd("SELECT accepted_at FROM offline_submissions WHERE attempt=$0 AND state='accepted'",row.Attempt);
                reason=OfflineSubmissionFlow.IsExactReceipt(actual,row.Account,row.Attempt,SubmissionIntentAt(row.Attempt),DateTimeOffset.UtcNow)&&
                    actual.Aid==row.Aid&&actual.Bvid==row.Bvid&&
                    stamp.ExecuteScalar() as string==actual.Completed.ToUniversalTime().ToString("O")?"":"MISMATCH";
            }
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){reason="READ_IO";}
        catch(Exception ex)when(ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or
            TimeoutException or FormatException or UnauthorizedAccessException or ArgumentException or Microsoft.Data.Sqlite.SqliteException){reason="READ_IO";}
        token.ThrowIfCancellationRequested();
        Atomic(()=>{
            if(Control()!=("simulation",generation)||!Submissions().Contains(row))return false;
            using var match=Cmd("""
                SELECT 1 FROM sample_delivery WHERE render_id=$0 AND show_id=$1 AND season=$2
                AND episode=$3 AND digest=$4 AND result=''
                """,delivery.RenderId,row.Show,row.Season,row.Episode,row.Version);
            if(match.ExecuteScalar()==null)return false;
            if(reason==""){
                Exec("UPDATE sample_delivery SET result='回读一致' WHERE render_id=$0",delivery.RenderId);
                Exec("DELETE FROM receipt_recheck WHERE attempt=$0",row.Attempt);
                ScheduleSeason(delivery);
                Event("SAMPLE_RESULT",delivery.RenderId+" 回读一致");
            }else{
                var n=Math.Min(30,1+(PendingReadbacks().GetValueOrDefault(row.Attempt)?.Failures??0));
                var due=DateTimeOffset.UtcNow.AddSeconds(Math.Min(900,30<<Math.Min(5,n-1)));
                Exec("INSERT OR REPLACE INTO receipt_recheck VALUES($0,$1,$2,$3)",row.Attempt,n,due.ToUnixTimeMilliseconds(),reason);
                Event("OFFLINE_READBACK_DEFERRED",$"{row.Attempt} reason={reason} next={due:O}");
            }
            return true;
        });
    }
}
