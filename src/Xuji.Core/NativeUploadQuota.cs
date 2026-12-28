namespace Xuji.Core;

public sealed partial class Store {
    public bool PostingHoldActive(long uid,DateTimeOffset now)=>
        UploadQuotaUntil(uid,now)!=null||SubmissionFrequencyUntil(uid,now)!=null||PreuploadUntil(uid,now)!=null||ManualUploadPaused();

    public DateTimeOffset? PreuploadUntil(long uid,DateTimeOffset now){
        if(uid<=0||!MigrationTable("native_preupload_backoff"))return null;
        using var q=Cmd("SELECT due FROM native_preupload_backoff WHERE uid=$0 AND due>$1",uid,now.UtcTicks);
        return q.ExecuteScalar() is long due?new DateTimeOffset(due,TimeSpan.Zero):null;
    }
    // HTTP 406 identifies the failed ticket request. Only a future
    // Retry-After can set a shared deadline for the preupload endpoint.
    internal DateTimeOffset? HoldPreupload(long uid,DateTimeOffset now,DateTimeOffset? platformDue)=>Atomic<DateTimeOffset?>(()=>{
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        if(platformDue is not {} due||due<=now)return PreuploadUntil(uid,now);
        Exec("CREATE TABLE IF NOT EXISTS native_preupload_backoff(uid INTEGER PRIMARY KEY,observed INTEGER,due INTEGER,failures INTEGER)");
        // The ticket dispatcher persists the refusal before releasing its
        // queue. The edit wrapper or UI may then report that same response.
        if(PreuploadUntil(uid,now) is {} active){
            if(due<=active)return active;
            Exec("UPDATE native_preupload_backoff SET due=$1 WHERE uid=$0",uid,due.UtcTicks);
            return due;
        }
        Exec("INSERT OR REPLACE INTO native_preupload_backoff VALUES($0,$1,$2,0)",uid,now.UtcTicks,due.UtcTicks);
        Event("NATIVE_PREUPLOAD_WAIT",$"预上传 HTTP 406，平台要求 {due.ToLocalTime():yyyy-MM-dd HH:mm:ss} 后再申请上传地址");
        return due;
    });

    public static bool SubmissionPollBlocksPreparation(DateTimeOffset? next,DateTimeOffset now,bool postingHeld)=>
        !postingHeld&&next is {} due&&now.ToUniversalTime()<due;

    // Read-only even for old installations that have never hit a submission limit.
    // Expiry is checked on read. Polling neither writes nor changes any account's gate.
    public DateTimeOffset? UploadQuotaUntil(long uid,DateTimeOffset now){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        using(var schema=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='native_upload_quota'"))
            if(schema.ExecuteScalar()==null)return null;
        using var query=Cmd("SELECT until_utc FROM native_upload_quota WHERE uid=$0",uid);
        var stored=query.ExecuteScalar();
        if(stored==null)return null;
        if(stored is not long ticks||ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks)
            throw new InvalidDataException("投稿额度恢复时间异常，已阻止继续投稿。");
        return ticks>now.UtcTicks?new DateTimeOffset(ticks,TimeSpan.Zero):null;
    }

    public DateTimeOffset StartUploadQuota(long uid,DateTimeOffset now)=>StartUploadQuota(uid,now,null);
    internal DateTimeOffset StartUploadQuota(long uid,DateTimeOffset now,Exception? refusal){
        var deadline=refusal==null?null:NativeCreator.QuotaDeadline(refusal);
        // Duplicated notifications do not restart the fallback. A later
        // explicit restriction may extend, but never shorten, an active hold.
        if(UploadQuotaUntil(uid,now) is {} existing&&!(deadline>existing))return existing;
        var until=deadline??now.ToUniversalTime().AddHours(24);
        return Atomic(()=>{
            // Another connection may have recorded the same response while we waited.
            if(UploadQuotaUntil(uid,now) is {} current&&!(deadline>current))return current;
            Exec("""
                CREATE TABLE IF NOT EXISTS native_upload_quota(
                    uid INTEGER PRIMARY KEY CHECK(uid>0),until_utc INTEGER NOT NULL CHECK(until_utc>0))
                """);
            Exec("""
                INSERT INTO native_upload_quota(uid,until_utc) VALUES($0,$1)
                ON CONFLICT(uid) DO UPDATE SET until_utc=excluded.until_utc
                """,uid,until.UtcTicks);
            return until;
        });
    }

    // A frequency refusal has no documented daily-quota meaning. Persist its
    // own conservative 24-hour recheck window so restarts cannot immediately
    // retry, while keeping it distinct from a confirmed daily quota.
    public DateTimeOffset? SubmissionFrequencyUntil(long uid,DateTimeOffset now){
        if(uid<=0)throw new ArgumentOutOfRangeException(nameof(uid));
        if(!MigrationTable("native_submission_frequency"))return null;
        using var query=Cmd("SELECT until_utc FROM native_submission_frequency WHERE uid=$0",uid);
        if(query.ExecuteScalar() is not long ticks)return null;
        var until=new DateTimeOffset(ticks,TimeSpan.Zero);
        return until>now.ToUniversalTime()?until:null;
    }
    public DateTimeOffset StartSubmissionFrequencyHold(long uid,DateTimeOffset now){
        if(uid<=0)throw new ArgumentOutOfRangeException(nameof(uid));
        if(SubmissionFrequencyUntil(uid,now) is {} existing)return existing;
        var until=now.ToUniversalTime().AddHours(24);
        return Atomic(()=>{
            if(SubmissionFrequencyUntil(uid,now) is {} current)return current;
            Exec("""
                CREATE TABLE IF NOT EXISTS native_submission_frequency(
                    uid INTEGER PRIMARY KEY CHECK(uid>0),until_utc INTEGER NOT NULL CHECK(until_utc>0))
                """);
            Exec("""
                INSERT INTO native_submission_frequency(uid,until_utc) VALUES($0,$1)
                ON CONFLICT(uid) DO UPDATE SET until_utc=excluded.until_utc
                """,uid,until.UtcTicks);
            return until;
        });
    }
}
