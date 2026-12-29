namespace Xuji.Core;

internal enum MultipartMode {Automatic,Exclusive,Parallel}

// A scheduling preference, never a posting hold or a grant. A local
// refusal can only reduce overlap for this account, never extend a retry.
internal readonly record struct MultipartPolicy(MultipartMode Mode,DateTimeOffset? Until){
    internal static readonly TimeSpan Window=TimeSpan.FromHours(1);
    internal bool ExclusiveAt(DateTimeOffset now)=>Mode==MultipartMode.Exclusive||
        Mode==MultipartMode.Automatic&&Until>now;
}

public sealed partial class Store {
    void EnsureMultipartPolicy()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_multipart_concurrency(
            uid INTEGER PRIMARY KEY CHECK(uid>0),mode INTEGER NOT NULL DEFAULT 0 CHECK(mode BETWEEN 0 AND 2),
            observed INTEGER NOT NULL DEFAULT 0)
        """);

    internal MultipartPolicy MultipartPreference(long uid){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        if(!MigrationTable("native_multipart_concurrency"))return default;
        using var command=Cmd("SELECT mode,observed FROM native_multipart_concurrency WHERE uid=$0",uid);
        using var row=command.ExecuteReader();
        if(!row.Read())return default;
        if(row[0] is not long mode||mode is <0 or >2||row[1] is not long ticks||ticks<0||
            ticks>DateTimeOffset.MaxValue.UtcTicks-MultipartPolicy.Window.Ticks)
            throw new InvalidDataException("本账号分 P 传输设置无法核实。");
        return new((MultipartMode)mode,ticks==0?null:new DateTimeOffset(ticks,TimeSpan.Zero)+MultipartPolicy.Window);
    }

    internal MultipartPolicy SetMultipartPreference(long uid,MultipartMode mode){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));
        return Atomic(()=>{
            EnsureMultipartPolicy();
            Exec("""
                INSERT INTO native_multipart_concurrency(uid,mode) VALUES($0,$1)
                ON CONFLICT(uid) DO UPDATE SET mode=excluded.mode
                """,uid,(int)mode);
            return MultipartPreference(uid);
        });
    }

    // Called once per actual multi-file ticket refusal, inside its account
    // lane. Do not infer it from a local wait or from a historical post.
    internal void RecordMultipartRefusal(long uid,DateTimeOffset received){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        try{
            EnsureMultipartPolicy();
            Exec("""
                INSERT INTO native_multipart_concurrency(uid,observed) VALUES($0,$1)
                ON CONFLICT(uid) DO UPDATE SET observed=MAX(observed,excluded.observed)
                """,uid,received.UtcTicks);
        }catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException){
            // A failed preference write cannot replace the actual 406. The
            // caller still needs it for the exact episode and its checkpoint.
        }
    }
}
