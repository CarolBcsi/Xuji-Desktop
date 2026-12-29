using System.Collections.Concurrent;
using System.Diagnostics;

namespace Xuji.Core;

// A local wait is never a second platform refusal. Do not attach this
// exception to a final POST or use it to release an edit reservation.
internal sealed class NativePreuploadWait(long uid,DateTimeOffset until,NativeTransferException? refusal=null,bool episodeOnly=false)
    : IOException($"{refusal?.SafeReason??"预上传 HTTP 406"}，{(episodeOnly?"仅本集暂缓":"等待平台允许")}，{until.ToLocalTime():MM-dd HH:mm:ss} 后重新核对。",refusal){
    internal long Uid=>uid;
    internal DateTimeOffset Until=>until;
    internal bool EpisodeOnly=>episodeOnly;
}

internal static class NativePreuploadGate {
    internal static void Check(Store? db,long uid){
        if(db?.PreuploadUntil(uid,DateTimeOffset.UtcNow) is {} until)
            throw new NativePreuploadWait(uid,until);
    }
    internal static async Task<T> RunAsync<T>(Store? db,long uid,Func<Task<T>> send,NativePost? original=null){
        Check(db,uid);
        if(original!=null&&original.Uid!=uid)throw new InvalidDataException("原稿账号与预上传授权不一致。");
        if(original!=null&&db?.PartRefusalUntil(original) is {} deferred&&deferred>DateTimeOffset.UtcNow)
            throw new NativePreuploadWait(uid,deferred,episodeOnly:true);
        try{return await send().ConfigureAwait(false);}
        catch(NativeTransferException error)when(db!=null&&error.PreuploadRefused406){
            var due=db.HoldPreupload(uid,DateTimeOffset.UtcNow,error.RetryAfter);
            if(due is {} shared)throw new NativePreuploadWait(uid,shared,error);
            if(original!=null){
                db.RememberPartRefusal(original,1,1,null);
                if(db.PartRefusalUntil(original) is {} retry)
                    throw new NativePreuploadWait(uid,retry,error,episodeOnly:true);
            }
            // Historical fallback may not yet have an original receipt.
            // Its caller still knows the exact queue row and must defer it.
            throw new NativePreuploadWait(uid,DateTimeOffset.UtcNow.AddMinutes(10),error,episodeOnly:true);
        }
    }
}

public sealed partial class NativeCreator {
    // Only the constructor with two injected test peers can select a clock.
    internal NativePreuploadSchedule? FixtureSchedule {get;init;}
    internal static InvalidDataException LocalFrequencyWait(DateTimeOffset until)=>
        new($"投稿频率等待中，{until.ToLocalTime():yyyy-MM-dd HH:mm:ss} 后复核。"){
            Data={[holdKey]=true,[submissionFrequencyKey]=true}};
}

public sealed partial class Store {
    // This reservation is only for starting a ticket GET. No transaction
    // spans a delay or a network request. Restarting cannot reset the gap.
    internal TimeSpan ReservePreuploadStart(long uid,Func<DateTimeOffset> utcNow,CancellationToken ct,
        DateTimeOffset? previous=null)=>Atomic(()=>{
        ct.ThrowIfCancellationRequested();
        var now=utcNow();
        if(PreuploadUntil(uid,now) is {} until)throw new NativePreuploadWait(uid,until);
        if(UploadQuotaUntil(uid,now) is {} day)throw new UploadQuotaWaitException(uid,day);
        if(SubmissionFrequencyUntil(uid,now) is {} frequency)throw NativeCreator.LocalFrequencyWait(frequency);
        if(ManualUploadPaused())throw new InvalidDataException("投稿已暂停，未发起预上传。");
        if(MigrationTable("native_ticket_slow")){
            using var slow=Cmd("SELECT observed FROM native_ticket_slow WHERE uid=$0",uid);
            if(slow.ExecuteScalar() is long observed){
                if(observed<=0||observed>DateTimeOffset.MaxValue.UtcTicks)
                    throw new InvalidDataException("上传限速时间异常，未发起传输。");
                var since=now-new DateTimeOffset(observed,TimeSpan.Zero);
                if(since<TimeSpan.FromSeconds(-30))throw new InvalidDataException("系统时钟已回拨，请核实预上传时间。");
                if(since<NativePreuploadSchedule.SpeedGap)return NativePreuploadSchedule.SpeedGap-since;
            }
        }
        Exec("CREATE TABLE IF NOT EXISTS native_preupload_start(uid INTEGER PRIMARY KEY,started INTEGER NOT NULL)");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_ticket_recent(
                uid INTEGER NOT NULL,started INTEGER NOT NULL,PRIMARY KEY(uid,started))
            """);
        using var query=Cmd("SELECT started FROM native_preupload_start WHERE uid=$0",uid);
        if(query.ExecuteScalar() is {} saved){
            if(saved is not long ticks||ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks)
                throw new InvalidDataException("预上传请求时间异常，未发起传输。");
            var elapsed=now-new DateTimeOffset(ticks,TimeSpan.Zero);
            if(elapsed<TimeSpan.FromSeconds(-30))throw new InvalidDataException("系统时钟已回拨，请核实预上传时间。");
            // Use the account's recent ticket starts, not the number of
            // completed episodes. Parallel transfers must share this budget.
            using var starts=Cmd("SELECT COUNT(*) FROM native_ticket_recent WHERE uid=$0 AND started>$1",
                uid,now.UtcTicks-TimeSpan.FromMinutes(15).Ticks);
            var recent=(long)starts.ExecuteScalar()!;
            long refused=0;
            if(MigrationTable("native_part_refusal")){
                // A 30-minute or longer cooldown expires outside the observation
                // window. Ease back in after the actual deadline, even after a restart.
                // This only spaces ticket starts and never extends a posting hold.
                using var failures=Cmd("""
                    SELECT COALESCE(SUM(CASE WHEN failures>=2 THEN 2 ELSE 1 END),0) FROM native_part_refusal
                    WHERE uid=$0 AND observed<=$2 AND
                          (observed>$1 OR (due>$3 AND due<=$2 AND due>observed))
                    """,uid,now.UtcTicks-TimeSpan.FromMinutes(30).Ticks,now.UtcTicks,
                        now.UtcTicks-TimeSpan.FromMinutes(15).Ticks);
                refused=(long)failures.ExecuteScalar()!;
            }
            if(previous?.UtcTicks==ticks&&elapsed>=TimeSpan.Zero&&refused==0){
                var wait=MultipartSpacing(uid,ticks,now);
                if(wait>TimeSpan.Zero)return wait;
            }else{
                var interval=NativePreuploadSchedule.Spacing(recent,refused);
                if(elapsed<interval)return interval-elapsed;
            }
        }
        ct.ThrowIfCancellationRequested();
        Exec("DELETE FROM native_ticket_recent WHERE uid=$0 AND started<=$1",uid,now.UtcTicks-TimeSpan.FromMinutes(15).Ticks);
        Exec("INSERT INTO native_ticket_recent VALUES($0,$1)",uid,now.UtcTicks);
        Exec("INSERT OR REPLACE INTO native_preupload_start VALUES($0,$1)",uid,now.UtcTicks);
        return TimeSpan.Zero;
    });
}

// Only the ticket request (including its refusal) owns this turn. The
// storage POST/PUT/merge and the final submission have separate lifetimes.
internal class NativePreuploadSchedule {
    internal static readonly NativePreuploadSchedule Shared=new();
    internal sealed class NotReady:Exception {}
    internal static readonly TimeSpan Gap=TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan SpeedGap=TimeSpan.FromMinutes(5);
    // Local smoothing, not a platform quota or a shared refusal. Sparse
    // transfers retain their normal cadence. Retry-After always takes precedence.
    internal static TimeSpan Spacing(long recent,long refused)=>
        refused>=2?TimeSpan.FromSeconds(120):
        recent>=4?TimeSpan.FromSeconds(110):
        refused>0?TimeSpan.FromSeconds(90):Gap;
    sealed class Lane {
        internal readonly SemaphoreSlim Turn=new(1,1);
        internal long? Last,SpeedWarning;
    }
    readonly ConcurrentDictionary<long,Lane> lanes=new();
    protected virtual DateTimeOffset UtcNow()=>DateTimeOffset.UtcNow;
    protected virtual long Timestamp()=>Stopwatch.GetTimestamp();
    protected virtual Task Delay(TimeSpan wait,CancellationToken ct)=>Task.Delay(wait,ct);
    internal async Task<T> Request<T>(Store db,long uid,Action guard,Func<Task<T>> send,
        IProgress<NativeProgress> progress,CancellationToken ct,bool multipart=false,NativePartCadence? cadence=null,bool ifReady=false){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        var lane=lanes.GetOrAdd(uid,static _=>new Lane());
        if(!lane.Turn.Wait(0,ct)){
            if(ifReady)throw new NotReady();
            progress.Report(new("等待同账号上一条上传地址请求返回"));
            await lane.Turn.WaitAsync(ct).ConfigureAwait(false);
        }
        try{
            var previous=multipart?cadence?.Previous:null;
            DateTimeOffset stamp=default;
            while(true){
                ct.ThrowIfCancellationRequested();
                guard();
                NativePreuploadGate.Check(db,uid);
                var delay=previous==null&&lane.Last is {} last?Gap-Stopwatch.GetElapsedTime(last,Timestamp()):TimeSpan.Zero;
                if(lane.SpeedWarning is {} warning){
                    var remaining=SpeedGap-Stopwatch.GetElapsedTime(warning,Timestamp());
                    if(remaining>delay)delay=remaining;
                }
                if(delay<=TimeSpan.Zero)delay=db.ReservePreuploadStart(uid,()=>stamp=UtcNow(),ct,previous);
                if(delay<=TimeSpan.Zero)break;
                if(ifReady)throw new NotReady();
                if(delay>TimeSpan.FromMinutes(10)+Gap)throw new InvalidDataException("系统时钟已回拨，请核实预上传时间。");
                var reason=previous==null?"账号预上传间隔":"分 P 近期取址较密";
                progress.Report(new($"{reason}，预计 {Math.Ceiling(delay.TotalSeconds)} 秒后再次申请"));
                // No lock on the database or the transfer itself while waiting.
                await Delay(delay>Gap?Gap:delay,ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            void SlowTickets(bool refused){
                lane.SpeedWarning=Timestamp();
                db.RecordPreuploadSpeed(uid,UtcNow(),refused);
            }
            cadence?.Started(stamp);
            lane.Last=Timestamp();
            try{return await send().ConfigureAwait(false);}
            catch(NativeTransferException refusal)when(refusal.PreuploadRefused406){
                var shared=db.HoldPreupload(uid,DateTimeOffset.UtcNow,refusal.RetryAfter);
                if(multipart&&shared==null&&refusal.RetryAfter==null)db.RecordMultipartRefusal(uid,UtcNow());
                if(refusal.PreuploadTooFast)SlowTickets(true);
                throw;
            }
            catch(Exception error)when(NativeCreator.PreuploadSpeedWait(error)){
                SlowTickets(false);
                throw;
            }
            catch(Exception error)when(NativeCreator.DailyQuotaReached(error)){
                db.StartUploadQuota(uid,DateTimeOffset.UtcNow,error);
                throw;
            }
            catch(Exception error)when(NativeCreator.SubmissionFrequencyRestricted(error)){
                db.StartSubmissionFrequencyHold(uid,DateTimeOffset.UtcNow);
                throw;
            }
        }finally{lane.Turn.Release();}
    }
}
