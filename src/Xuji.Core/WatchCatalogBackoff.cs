using System.Net.Http.Headers;

namespace Xuji.Core;

// Live eligibility comes from a catalogue HTTP exchange, never a translated
// exception or a media response. Old structured manual reviews migrate separately.
internal sealed record WatchCatalogBackoff(int Status,bool Known,bool Catalog,DateTimeOffset? RetryAt){
    internal bool Automatic=>Status==429&&Known&&Catalog;
    internal bool Authentication{get;init;}
    internal string? Challenge{get;init;}
    internal bool PublicReview=>Known&&Catalog&&(Status is 403 or 456||
        RetryAt!=null&&Status is 408 or 500 or 502 or 503 or 504 or 522||
        Status==200&&Challenge is "站点要求验证" or "站点要求滑块验证");
    internal string Reason=>Challenge??WatchOutcome.HoldReason(Status is 401 or 403 or 407 or 412 or 429 or 451 or 456
        ?$"HTTP {Status}":RetryAt!=null||!Known?"Retry-After":"");
    internal static WatchCatalogBackoff Measure(HttpResponseMessage response,Uri requested,bool catalog){
        var now=DateTimeOffset.UtcNow;
        bool known=true;
        DateTimeOffset? until=null;
        if(response.Headers.NonValidated.TryGetValues("Retry-After",out var values)){
            if(values.ToArray() is not [var text]||!RetryConditionHeaderValue.TryParse(text,out var retry))
                known=false;
            else if(retry.Delta is {} delay)
                until=delay>DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delay;
            else until=retry.Date;
        }
        bool authentication=response.Headers.NonValidated.Contains("WWW-Authenticate")||
            response.Headers.NonValidated.Contains("Proxy-Authenticate");
        bool exact=requested is {Scheme:"https",IsDefaultPort:true,UserInfo.Length:0}&&!authentication&&
            (response.RequestMessage?.RequestUri==null||response.RequestMessage.RequestUri==requested);
        return new((int)response.StatusCode,known,catalog&&exact,until){Authentication=authentication};
    }
    static readonly object Key=new();
    internal InvalidDataException Failure()=>new($"目录接口返回 HTTP {Status}。"){Data={[Key]=this}};
    internal static WatchCatalogBackoff? Of(Exception error)=>error.Data[Key] as WatchCatalogBackoff;
    internal static long Deadline(DateTimeOffset value)=>Math.Min(DateTimeOffset.MaxValue.ToUnixTimeSeconds(),
        value.ToUnixTimeSeconds()+(value.UtcTicks%TimeSpan.TicksPerSecond==0?0:1));
    internal long Earliest(DateTimeOffset now)=>Deadline(RetryAt is {} due&&due>now.AddHours(1)?due:now.AddHours(1));
}

internal sealed record WatchCatalogPermit(string Source,string Host,long Since,string Version,long Generation,bool Public=false);

public sealed partial class Store {
    void WatchProbeTables()=>Exec("""
        CREATE TABLE IF NOT EXISTS online_watch_probe(host TEXT PRIMARY KEY,since INTEGER NOT NULL,due INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS online_watch_catalog_limit(
          host TEXT PRIMARY KEY,since INTEGER NOT NULL,provider TEXT NOT NULL,status INTEGER NOT NULL,
          version TEXT NOT NULL,reserved INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS online_watch_public_review(
          host TEXT PRIMARY KEY,since INTEGER NOT NULL,provider TEXT NOT NULL,version TEXT NOT NULL,
          failures INTEGER NOT NULL,reserved INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS online_watch_review_turn(id INTEGER PRIMARY KEY,due INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS online_watch_rice_catalog(
          id INTEGER PRIMARY KEY CHECK(id=1),since INTEGER NOT NULL,verified INTEGER NOT NULL);
        """);
    void ExtendWatchProbe(string host,long since,long due)=>Exec("""
        INSERT INTO online_watch_probe(host,since,due) VALUES($0,$1,$2)
        ON CONFLICT(host) DO UPDATE SET since=excluded.since,
          due=CASE WHEN since=excluded.since THEN max(due,excluded.due) ELSE excluded.due END
        """,host,since,due);

    // Only catalogue calls may provide the Catalog marker. A second hold on
    // a host cannot promote a manual block to one that may recover on its own.
    internal void PauseCatalogResponse(string host,WatchCatalogBackoff response){
        InitOnlineWatch();
        var now=DateTimeOffset.UtcNow;
        var provider=response.Automatic||response.PublicReview?SourceProviders().Where(p=>p.SupportsDownload&&WatchCatalogHost(p)==host).Take(2).ToArray():[];
        var eligible=provider is [{Enabled:true,DownloadAllowed:true} active]&&WatchSupported(active.Id)&&
            (response.Automatic||active.Id!="AniCh")&&
            !FeedPauses().Any(p=>p.Source==active.Id||WatchHostPaused([p.Host],host));
        Atomic(()=>{
            WatchProbeTables();
            using var add=Cmd("INSERT OR IGNORE INTO online_watch_hold(host,since) VALUES($0,$1)",host,now.ToUnixTimeSeconds());
            bool created=add.ExecuteNonQuery()==1;
            using var q=Cmd("SELECT since FROM online_watch_hold WHERE host=$0",host);
            if(q.ExecuteScalar() is not long since)return false;
            ExtendWatchProbe(host,since,response.Earliest(now));
            // A newer denial, malformed header, or cross-service response
            // invalidates any in-flight permission to clear the previous hold.
            var previous=ReadCatalogPermit(host,since,0);
            CancelCatalogRecovery(host);
            if(host==RicePlayer&&(!created||!response.Known||response.Authentication))
                Exec("INSERT OR REPLACE INTO online_watch_rice_catalog VALUES(1,$0,0)",since);
            if(eligible&&(created||previous?.Source==provider[0].Id))
                GrantCatalogPermit(host,since,provider[0].Id,response.PublicReview,0);
            if(created)Event("ONLINE_WATCH_HOLD",host+" · "+response.Reason);
            return true;
        });
    }
    void CancelCatalogRecovery(string host){
        if(MigrationTable("online_watch_catalog_limit"))Exec("DELETE FROM online_watch_catalog_limit WHERE host=$0",host);
        if(MigrationTable("online_watch_public_review"))Exec("DELETE FROM online_watch_public_review WHERE host=$0",host);
    }
    bool CurrentCatalogPermit(WatchCatalogPermit permit,bool reserved){
        using var query=Cmd(permit.Public?"""
            SELECT 1 FROM online_watch_public_review
            WHERE host=$0 AND since=$1 AND provider=$2 AND version=$3 AND reserved=$4
            """:"""
            SELECT 1 FROM online_watch_catalog_limit
            WHERE host=$0 AND since=$1 AND provider=$2 AND status=429 AND version=$3 AND reserved=$4
            """,permit.Host,permit.Since,permit.Source,permit.Version,reserved?1:0);
        return query.ExecuteScalar()!=null;
    }
    internal async Task<SourceHoldReview?> ReviewDueCatalogAsync(bool integrated,(string Intent,long Generation) control,
        CancellationToken ct,HttpMessageHandler? transport=null,AniChCatalogSchedule? schedule=null){
        ct.ThrowIfCancellationRequested();
        if(!integrated||control.Intent!="simulation"||Control()!=control||Dispatch().Mode!=WorkMode.Prepare||
           !MigrationTable("online_watch_hold")||Pauses().Any(p=>p.Paused&&p.Scope=="preparation"))return null;
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        WatchProbeTables();
        PreparePublicReviews(now);
        if(ReviewTurnBusy(now))return null;
        var due=new List<WatchCatalogPermit>();
        using(var q=Cmd("""
            SELECT c.provider,c.host,c.since,c.version,c.isPublic FROM (
              SELECT provider,host,since,version,0 isPublic FROM online_watch_catalog_limit WHERE status=429 AND reserved=0
              UNION ALL
              SELECT provider,host,since,version,1 FROM online_watch_public_review WHERE reserved=0 AND provider<>'AniCh'
            ) c
            JOIN online_watch_hold h ON h.host=c.host AND h.since=c.since
            JOIN online_watch_probe p ON p.host=c.host AND p.since=c.since
            WHERE c.since>0 AND c.since<=$0-3600
             AND p.due>=c.since+3600 AND p.due<=$0 ORDER BY p.due,c.isPublic,c.host
            """,now))
        using(var read=q.ExecuteReader())
            while(read.Read())due.Add(new(read.GetString(0),read.GetString(1),read.GetInt64(2),read.GetString(3),control.Generation,read.GetInt32(4)==1));
        foreach(var permit in due){
            ct.ThrowIfCancellationRequested();
            if(Control()!=control||Dispatch().Mode!=WorkMode.Prepare)return null;
            if(!Guid.TryParseExact(permit.Version,"N",out _)||
                ConflictingReviewHold(permit.Host))continue;
            try{
                return await ReviewSourceHoldAsync(permit.Source,permit.Host,permit.Since,ct,transport,permit,schedule)
                    .ConfigureAwait(false);
            }catch(Exception error)when(!ct.IsCancellationRequested&&error is InvalidOperationException or
                IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or TimeoutException){
                // Stale permissions and missing bindings are not HTTP failures.
                // Move on only if there has not yet been a request this turn.
                if(!CurrentCatalogPermit(permit,false))return null;
            }
        }
        return null;
    }
}
