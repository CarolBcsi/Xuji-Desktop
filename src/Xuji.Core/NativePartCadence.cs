namespace Xuji.Core;

// Owned by a single in-memory multipart transfer. Only a successful merge
// and a unique returned media ID can pass this stamp to the next file.
// A new invocation, a failed GET or another upload cannot inherit it.
internal sealed class NativePartCadence {
    DateTimeOffset? pending;
    internal DateTimeOffset? Previous {get;private set;}
    DateTimeOffset? predecessor;
    internal NativePartCadence? Following()=>pending is {} stamp?new(){predecessor=stamp,Previous=stamp}:null;
    internal bool Adopt(NativePartCadence next){
        if(pending!=null||Previous==null||next.predecessor!=Previous||next.pending is not {} ready)return false;
        Started(ready);
        next.pending=null;
        return true;
    }
    internal void Started(DateTimeOffset stamp){
        Previous=null;
        pending=stamp;
    }
    internal void Confirmed(){
        Previous=pending;
        pending=null;
    }
}

public sealed partial class Store {
    // Do not inject a fixed gap between files. Bound the whole batch by
    // the rolling account budget, including interrupted requests. This is
    // a local observation-based ceiling, never an advertised platform quota.
    TimeSpan MultipartSpacing(long uid,long ticks,DateTimeOffset now){
        using var recent=Cmd("""
            SELECT started FROM native_ticket_recent
            WHERE uid=$0 AND started>$1 ORDER BY started DESC LIMIT 7
            """,uid,now.UtcTicks-TimeSpan.FromMinutes(10).Ticks);
        using var reader=recent.ExecuteReader();
        int i=0;
        while(reader.Read()){
            long stamp=reader.GetInt64(0);
            if(stamp>ticks||i==0&&stamp!=ticks)
                throw new InvalidDataException("预上传最近时间与合并回执不符。");
            if(++i==7)return TimeSpan.FromMinutes(10)-TimeSpan.FromTicks(now.UtcTicks-stamp);
        }
        // Never duplicate an account timestamp, even with a coarse system clock.
        return ticks==now.UtcTicks?TimeSpan.FromMilliseconds(1):TimeSpan.Zero;
    }
}
