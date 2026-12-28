using System.Globalization;
using System.Text.Json.Serialization;

namespace Xuji.Core;

internal sealed record WatchHostStatus(string Host){
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? HeldSince{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public long? HeldSinceUnix=>HeldSince?.ToUnixTimeSeconds();
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ReviewAfter{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogReview{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogPolicy{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? CatalogFailures{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CheckedAt{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? CheckResult{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? CheckReason{get;init;}
    public bool Held{get;init;}
    internal string SummaryLabel=>!Held?"目录可用":(CheckReason??Reason??"") switch{
        "HTTP 403"=>"拒绝访问 (403)","HTTP 429" or "站点限制请求频率"=>"站点限频",
        "HTTP 401" or "登录或账号权限待核实"=>"需要登录","HTTP 407"=>"代理需认证",
        "HTTP 412" or "HTTP 456" or "HTTP 451" or "站点拒绝"=>"站点限制访问",
        "站点要求滑块验证"=>"需滑块验证","站点要求验证"=>"需站点验证",
        "服务端要求等待（Retry-After）"=>"站点要求等待",
        "目录结构或作品匹配未确认"=>"未核实作品",
        "超时" or "域名解析失败" or "代理连接失败" or "传输中断" or "连接中断"=>CheckReason??Reason!,
        _=>"暂不可用"
    };
    internal string ReviewLabel(DateTimeOffset now){
        if(!Held)return SummaryLabel;
        if(CatalogReview=="metadataOnly")return "目录已核实 · 播放仍暂停（"+SummaryLabel+"）";
        if(CatalogReview=="claimed"&&ReviewAfter>now)return SummaryLabel+" · 正在复查目录";
        string when=ReviewAfter is {} due&&due>now
            ?due.ToLocalTime().ToString(due.LocalDateTime.Date==now.LocalDateTime.Date?"HH:mm:ss":"MM-dd HH:mm:ss")+" 后":"";
        return SummaryLabel+" · "+when+(CatalogReview=="pending"?"自动复查目录":"可复查目录");
    }
}

public sealed partial class Store{
    internal static string? WatchCatalogHost(SourceProvider provider)=>provider.Id=="AniCh"?AniChWatchHost:
        provider.Subscription?.SearchUrl("")?.IdnHost??LookupAddress(provider,"")?.IdnHost;

    // Snapshot only. A previously successful request cannot establish that a
    // later hold has cleared. Legacy records supplied only host and timestamp.
    internal WatchHostStatus[] WatchHostStatuses(){
        if(!MigrationTable("online_watch_hold"))return [];
        var rows=new Dictionary<string,WatchHostStatus>(StringComparer.OrdinalIgnoreCase);
        static bool Domain(string host)=>host.Length is >0 and <=253&&host.Contains('.')&&
            host.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-')&&Uri.CheckHostName(host)==UriHostNameType.Dns;
        using(var query=Cmd("SELECT host,since FROM online_watch_hold ORDER BY host"))
        using(var read=query.ExecuteReader()){
            while(read.Read()){
                string host=read.GetString(0);
                if(!Domain(host))continue;
                var since=read.GetInt64(1);
                DateTimeOffset? held=since is >0 and <=253402300799?DateTimeOffset.FromUnixTimeSeconds(since):null;
                rows[host]=new(host){Held=true,HeldSince=held,ReviewAfter=since<=253402297199?held?.AddHours(1):null};
            }
        }
        if(MigrationTable("online_watch_probe")){
            using var q=Cmd("SELECT host,since,due FROM online_watch_probe");
            using var r=q.ExecuteReader();
            while(r.Read()){
                var host=r.GetString(0);
                if(rows.TryGetValue(host,out var row)&&row.HeldSinceUnix==r.GetInt64(1)&&r.GetInt64(2) is >0 and <=253402300799){
                    var due=DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2));
                    if(due>row.ReviewAfter)rows[host]=row with{ReviewAfter=due};
                }
            }
        }
        if(MigrationTable("online_watch_catalog_limit")&&MigrationTable("online_watch_probe")){
            using var q=Cmd("""
                SELECT c.host,c.since,c.reserved,c.version FROM online_watch_catalog_limit c
                JOIN online_watch_probe p ON p.host=c.host AND p.since=c.since
                WHERE c.status=429 AND c.reserved IN (0,1) AND p.due>=c.since+3600
                """);
            using var r=q.ExecuteReader();
            while(r.Read()){
                var host=r.GetString(0);
                if(rows.TryGetValue(host,out var row)&&row.HeldSinceUnix==r.GetInt64(1)&&
                   Guid.TryParseExact(r.GetString(3),"N",out _))
                    // A process can exit after sending the single authorised probe.
                    // Expiry ends the in-progress display, never grants another request.
                    rows[host]=row with{CatalogPolicy="rateLimit",CatalogReview=r.GetInt64(2)==0?"pending":
                        row.ReviewAfter>DateTimeOffset.UtcNow?"claimed":null,Reason="HTTP 429"};
            }
        }
        if(MigrationTable("online_watch_public_review")&&MigrationTable("online_watch_probe")){
            using var q=Cmd("""
                SELECT c.host,c.since,c.reserved,c.version,c.failures,p.due FROM online_watch_public_review c
                JOIN online_watch_probe p ON p.host=c.host AND p.since=c.since
                WHERE c.reserved IN (0,1) AND p.due>=c.since+3600 AND c.provider<>'AniCh'
                """);
            using var r=q.ExecuteReader();
            while(r.Read()){
                var host=r.GetString(0);
                if(rows.TryGetValue(host,out var row)&&row.HeldSinceUnix==r.GetInt64(1)&&
                    Guid.TryParseExact(r.GetString(3),"N",out _)&&r.GetInt64(4) is >=0 and <=1000000)
                    rows[host]=row with{CatalogPolicy=host==RicePlayer?"metadataOnly":"publicCatalog",CatalogFailures=r.GetInt32(4),
                        CatalogReview=r.GetInt32(2)==1&&r.GetInt64(5)>DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3540
                            ?"claimed":"pending"};
            }
        }
        if(rows.TryGetValue(RicePlayer,out var player)&&RiceCatalogVerified())
            rows[RicePlayer]=player with{CatalogPolicy="metadataOnly",CatalogReview="metadataOnly",ReviewAfter=null};
        // Retain a bounded history, never expose raw event strings. A missing
        // or malformed reason stays absent, including for pre-upgrade holds.
        using var log=Cmd("""
            SELECT at,kind,detail FROM events WHERE kind IN ('ONLINE_WATCH_HOLD','ONLINE_WATCH_RECHECK')
            ORDER BY id DESC LIMIT 512
            """);
        using var scan=log.ExecuteReader();
        while(scan.Read()){
            if(!DateTimeOffset.TryParseExact(scan.GetString(0),"O",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var at)||at>DateTimeOffset.UtcNow)continue;
            var parts=scan.GetString(2).Split(" · ",StringSplitOptions.None);
            if(parts.Length is not (2 or 4)||!Domain(parts[0]))continue;
            string host=parts[0],label=parts[1];
            string? detail=null;
            if(parts.Length==4){
                if(scan.GetString(1)!="ONLINE_WATCH_RECHECK"||label is not ("站点暂停" or "目录未核实")||
                   !rows.TryGetValue(host,out var held)||!held.Held||
                   !long.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var stamp)||stamp!=held.HeldSinceUnix)continue;
                var code=parts[2];
                if(code is "超时" or "域名解析失败" or "代理连接失败" or "传输中断" or "连接中断" or "目录结构或作品匹配未确认"||
                   code==WatchOutcome.HoldReason(code)||code.Length==8&&code.StartsWith("HTTP ",StringComparison.Ordinal)&&
                   int.TryParse(code.AsSpan(5),NumberStyles.None,CultureInfo.InvariantCulture,out int http)&&http is >=300 and <=599)
                    detail=code;
            }
            if(scan.GetString(1)=="ONLINE_WATCH_HOLD"){
                if(rows.TryGetValue(host,out var row)&&row.HeldSince is {} since&&row.Reason==null&&
                   at>=since&&at-since<TimeSpan.FromMinutes(1)&&WatchOutcome.HoldReason(label)==label)
                    rows[host]=row with{Reason=label};
                continue;
            }
            if(label is not ("目录可读" or "目录未核实" or "站点暂停")&&
               (host!=FsdmHost||label is not ("公开周表可读" or "公开周表未核实")))continue;
            var current=rows.GetValueOrDefault(host)??new(host);
            if(current.CheckedAt==null&&(!current.Held||current.HeldSince<=at))
                rows[host]=current with{CheckedAt=at,CheckResult=label,CheckReason=detail};
        }
        return rows.Values.ToArray();
    }
}
