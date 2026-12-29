namespace Xuji.Core;

public sealed partial class Store{
    static readonly HttpRequestOptionsKey<Action<string>> CatalogChallenge=new("Xuji.PublicCatalogChallenge");

    static void RejectLoginPage(string text){
        if(System.Text.RegularExpressions.Regex.IsMatch(text,
            @"<title[^>]*>\s*(会员登录|用户登录|账号登录|登录|登入|Sign in|Log in|Login)|请先登录|請先登入|登录后才能|登入後才能",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.NonBacktracking))
            throw new UnauthorizedAccessException("登录或账号权限待核实");
    }

    WatchCatalogPermit? ReadCatalogPermit(string host,long since,long generation){
        using var q=Cmd("""
            SELECT provider,version,0 FROM online_watch_catalog_limit WHERE host=$0 AND since=$1 AND status=429
            UNION ALL
            SELECT provider,version,1 FROM online_watch_public_review WHERE host=$0 AND since=$1
            """,host,since);
        using var read=q.ExecuteReader();
        if(!read.Read())return null;
        var permit=new WatchCatalogPermit(read.GetString(0),host,since,read.GetString(1),generation,read.GetInt32(2)==1);
        return read.Read()?null:permit;
    }

    void GrantCatalogPermit(string host,long since,string source,bool publicReview,int failures){
        var version=Guid.NewGuid().ToString("N");
        if(!publicReview)Exec("""
            INSERT INTO online_watch_catalog_limit(host,since,provider,status,version) VALUES($0,$1,$2,429,$3)
            """,host,since,source,version);
        else if(source!="AniCh")Exec("""
            INSERT INTO online_watch_public_review(host,since,provider,version,failures) VALUES($0,$1,$2,$3,$4)
            """,host,since,source,version,failures);
    }

    bool ReviewTurnBusy(long now){
        using var turn=Cmd("SELECT 1 FROM online_watch_review_turn WHERE id=1 AND due>$0",now);
        return turn.ExecuteScalar()!=null;
    }

    // Only a recent, structured result of the previous release's explicit
    // one-request review qualifies. A host, a 403 log or a media hold alone
    // cannot identify a catalogue. Consume this migration once per database.
    void PreparePublicReviews(long now){
        Atomic(()=>{
            PrepareRiceCatalog(now);
            PreparePriorSubscriptions(now);
            using var marker=Cmd("INSERT OR IGNORE INTO online_watch_review_turn VALUES(0,$0)",now);
            if(marker.ExecuteNonQuery()==1){
                foreach(var row in WatchHostStatuses()){
                    if(!row.Held||row.HeldSinceUnix is not long since||row.CheckedAt is not {} checkedAt||
                       checkedAt.ToUnixTimeSeconds()<Math.Max(now-86400,since+3600)||
                       ReadCatalogPermit(row.Host,since,0)!=null||
                       OnlineWatchHolds().Any(h=>h!=row.Host&&WatchHostPaused([h],row.Host)))continue;
                    int delay=(row.CheckResult,row.CheckReason) switch{
                        ("站点暂停","HTTP 403" or "HTTP 456" or "站点要求验证" or "站点要求滑块验证")=>3600,
                        ("目录未核实","目录结构或作品匹配未确认" or "超时" or "域名解析失败" or
                            "代理连接失败" or "传输中断" or "连接中断")=>60,
                        _=>0
                    };
                    if(delay==0)continue;
                    using var probe=Cmd("SELECT due FROM online_watch_probe WHERE host=$0 AND since=$1",row.Host,since);
                    if(probe.ExecuteScalar() is not long due||due is <=0 or >253402300799||
                       Math.Abs(due-checkedAt.ToUnixTimeSeconds()-delay)>2)continue;
                    try{
                        var provider=ReviewProvider(row.Host);
                        if(provider.Id=="AniCh")continue;
                        _=ReviewTarget(provider);
                        GrantCatalogPermit(row.Host,since,provider.Id,true,1);
                        ExtendWatchProbe(row.Host,since,WatchCatalogBackoff.Deadline(checkedAt.AddHours(1)));
                    }catch(Exception e)when(BatchSiteFailure(e)){continue;}
                }
            }
            // A cancelled public read has its own durable hour of cooldown.
            // Invalidate its version before the next read. Never recycle a
            // consumed one-shot 429 token in this way.
            Exec("""
                UPDATE online_watch_public_review AS c SET reserved=0,version=lower(hex(randomblob(16)))
                WHERE reserved=1 AND EXISTS(SELECT 1 FROM online_watch_probe p
                  WHERE p.host=c.host AND p.since=c.since AND p.due<=$0)
                """,now);
            return true;
        });
    }
}
