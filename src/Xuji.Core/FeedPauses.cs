namespace Xuji.Core;

public sealed record FeedPause(string Host,string Source,string Reason,DateTimeOffset Since,DateTimeOffset Until,
    string Revision,long ReviewedGeneration) {
    public string Deadline=>Until.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
    public string State(DateTimeOffset now,long generation)=>now<Until?"冷却中":
        generation==ReviewedGeneration?"已复核 · 待原请求验证":"待人工复核";
}

public sealed partial class Store {
    void InitFeedPauses()=>Exec("""
        CREATE TABLE IF NOT EXISTS feed_pause(
          host TEXT PRIMARY KEY, source TEXT NOT NULL, reason TEXT NOT NULL,
          since INTEGER NOT NULL, until INTEGER NOT NULL, revision TEXT NOT NULL,
          reviewed_generation INTEGER NOT NULL, scope TEXT NOT NULL)
        """);
    public List<FeedPause> FeedPauses(){
        InitFeedPauses();
        using var q=Cmd("SELECT host,source,reason,since,until,revision,reviewed_generation FROM feed_pause ORDER BY until,host");
        using var r=q.ExecuteReader();
        var rows=new List<FeedPause>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),new(r.GetInt64(3),TimeSpan.Zero),
            new(r.GetInt64(4),TimeSpan.Zero),r.GetString(5),r.GetInt64(6)));
        return rows;
    }

    // Reviewing the exact notice grants no network permission. The next separately
    // authorized read in this generation may prove recovery once, on the same resource.
    public void ReviewFeedPause(FeedPause pause)=>ReviewFeedPause(pause,TimeProvider.System);
    internal void ReviewFeedPause(FeedPause pause,TimeProvider clock)=>Atomic(()=>{
        var control=Control();
        if(control.Intent!="simulation")throw new InvalidOperationException("队列已停止，不能确认下一次复核。");
        var row=FeedPauses().SingleOrDefault(x=>x.Host==pause.Host);
        if(row!=pause||row.ReviewedGeneration==control.Generation)
            throw new InvalidOperationException("通知已变化或已确认，请刷新。");
        if(clock.GetUtcNow()<row.Until)throw new InvalidOperationException("冷却尚未结束，最早复核："+row.Deadline);
        Exec("UPDATE feed_pause SET reviewed_generation=$0,revision=$1 WHERE host=$2",control.Generation,Guid.NewGuid().ToString("N"),row.Host);
        Event("FEED_REVIEW",row.Source+" · 已人工处理，仍暂停至完整内容核验通过");
        return true;
    });

    static FeedReport HoldNotice(string reason)=>new("blocked",reason,"",0,[]);
    // A new attempt is consumed before I/O. A crash, timeout or invalid response
    // never clears the hold or entitles a second probe to proceed automatically.
    (string? Ticket,FeedReport? Refused) BeginFeedVisit(string host,string scope,TimeProvider clock,Action guard)=>Atomic<(string?,FeedReport?)>(()=>{
        guard();
        var row=FeedPauses().SingleOrDefault(x=>x.Host==host);
        if(row==null)return (null,null);
        var now=clock.GetUtcNow();
        if(now<row.Until||row.ReviewedGeneration!=Control().Generation)
            return (null,HoldNotice($"{row.Reason} · {row.State(now,Control().Generation)} · 最早复核 {row.Deadline}"));
        using(var q=Cmd("SELECT scope FROM feed_pause WHERE host=$0",host))
            if(q.ExecuteScalar() as string!=scope)return (null,HoldNotice("分站仍暂停，请用原来源、番季和原地址复核。"));
        var ticket=Guid.NewGuid().ToString("N");
        Exec("UPDATE feed_pause SET reviewed_generation=-1,revision=$0,until=$1 WHERE host=$2",ticket,now.AddMinutes(15).UtcTicks,host);
        Event("FEED_PROBE",row.Source+" · 本次复核已占用，若失败请重新人工核对");
        return (ticket,null);
    });

    FeedReport SuspendFeed(string host,string source,string scope,string reason,DateTimeOffset now,
        DateTimeOffset due,Action guard)=>Atomic(()=>{
        guard();
        var previous=FeedPauses().SingleOrDefault(x=>x.Host==host);
        if(previous!=null&&previous.Until>due)due=previous.Until;
        Exec("INSERT OR REPLACE INTO feed_pause VALUES($0,$1,$2,$3,$4,$5,-1,$6)",
            host,source,reason,now.UtcTicks,due.UtcTicks,Guid.NewGuid().ToString("N"),scope);
        Event("FEED_PAUSED",$"{source} · {reason} · 最早复核 {due:O}");
        return HoldNotice($"{reason}；本站暂停，最早复核 {due.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}，需人工处理。");
    });

    bool FeedVisitCurrent(string host,string? ticket){
        using var q=Cmd("SELECT revision FROM feed_pause WHERE host=$0",host);
        return q.ExecuteScalar() as string==ticket;
    }
    // A failed recheck must not leak a subset of new episodes into the observation list.
    sealed class FeedConflict:Exception {}
    FeedReport CommitFeedVisit(string host,string? ticket,string source,string show,int season,FeedReport report,
        Action guard,CancellationToken token){
        try{
            return Atomic(()=>{
                guard();
                if(!FeedVisitCurrent(host,ticket))return HoldNotice("复核期间分站状态变化，请刷新。");
                if(report.Entries.Length==0)return report;
                var result=CommitFeedSnapshot(source,show,season,report,token);
                if(ticket!=null){
                    if(result.Status!="ok"||result.Entries.Length==0)throw new FeedConflict();
                    Exec("DELETE FROM feed_pause WHERE host=$0 AND revision=$1",host,ticket);
                    Event("FEED_RESUMED",source+" · 原请求完整有效，解除本站暂停");
                }
                guard();
                return result;
            });
        }catch(FeedConflict){return HoldNotice("历史附件冲突，未写入本轮内容，分站仍暂停。");}
    }
}
