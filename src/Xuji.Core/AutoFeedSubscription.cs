using System.Text.Json;
namespace Xuji.Core;

public sealed record AutoFeedSubscription(string Show,int Season,string Source,string Url,bool Download,
    string Binding,string Key,string Revision,long Visited,long Due,int Failures,string Status){
    public string Label=>$"{Show} S{Season} · {Source} · {(Url==""?"已撤销":Download?"同域下载":"只存链接")} · {Status}"+
        (Due==0?"":$" · 下次 {new DateTimeOffset(Due,TimeSpan.Zero).ToLocalTime():MM-dd HH:mm}");
}

public sealed partial class Store {
    void InitAutoFeeds()=>Exec("""
        CREATE TABLE IF NOT EXISTS auto_feed_subscription(
          show TEXT NOT NULL,season INTEGER NOT NULL,source TEXT NOT NULL,url TEXT NOT NULL,
          download INTEGER NOT NULL,binding TEXT NOT NULL,stamp TEXT NOT NULL,revision TEXT NOT NULL,
          visited INTEGER NOT NULL,due INTEGER NOT NULL,failures INTEGER NOT NULL,status TEXT NOT NULL,
          PRIMARY KEY(show,season,source))
        """);
    public AutoFeedSubscription[] AutoFeeds(string? show=null){
        if(!MigrationTable("auto_feed_subscription"))return [];
        using var cmd=Cmd("""
            SELECT show,season,source,url,download,binding,stamp,revision,visited,due,failures,status
            FROM auto_feed_subscription WHERE $0='' OR show=$0 ORDER BY show,season,source
            """,show??"");
        using var r=cmd.ExecuteReader();
        var result=new List<AutoFeedSubscription>();
        while(r.Read())result.Add(new(r.GetString(0),r.GetInt32(1),r.GetString(2),r.GetString(3),r.GetBoolean(4),
            r.GetString(5),r.GetString(6),r.GetString(7),r.GetInt64(8),r.GetInt64(9),r.GetInt32(10),r.GetString(11)));
        return result.ToArray();
    }
    string AutoBinding(SourceCandidate hit)=>FeedKey(new{hit,subject=BangumiFor(hit.Show),provider=Provider(hit.Source).Profile});
    SourceCandidate AutoBindingChoice(string show,int season,string source){
        var hits=SourceCandidates(show,season).Where(x=>x.Bound&&x.Source==source).ToArray();
        if(hits.Length!=1||hits[0].Verdict!="精确")throw new InvalidOperationException("需要唯一精确的已选来源。");
        CurrentChoice(hits[0]);
        return hits[0];
    }

    public void SaveAutoFeed(SourceCandidate hit,Uri url,bool allowPolling,bool allowDownload)=>
        Atomic(()=>SaveAutoFeedInTransaction(hit,url,allowPolling,allowDownload,null));
    bool SaveAutoFeedInTransaction(SourceCandidate hit,Uri url,bool allowPolling,bool allowDownload,Action? check){
        ShelfStopped();
        if(!allowPolling)throw new InvalidOperationException("须授权持续读取订阅及保存附件链接。");
        ValidateFeedAddress(hit.Source,hit.Show,hit.Season,url);
        if(allowDownload&&!AllowedMediaHost(hit.Source,url))
            throw new InvalidOperationException("请勾选来源的下载权限，并核对该站的订阅域名。");
        check?.Invoke();
        if(AutoBindingChoice(hit.Show,hit.Season,hit.Source)!=hit||!ShelfShow(hit.Show,hit.Season).Tracking)
            throw new InvalidOperationException("需开启追踪并核实来源。");
        InitAutoFeeds();
        Exec("""
            INSERT OR REPLACE INTO auto_feed_subscription
            VALUES($0,$1,$2,$3,$4,$5,$6,'',0,0,0,'待首次刷新')
            """,hit.Show,hit.Season,hit.Source,url.AbsoluteUri,allowDownload,AutoBinding(hit),Guid.NewGuid().ToString("N"));
        Event("AUTO_FEED_SUBSCRIBE",$"{hit.Show} S{hit.Season} · {hit.Source} · {(allowDownload?"允许同域附件":"仅链接")}");
        return true;
    }
    public void RevokeAutoFeed(AutoFeedSubscription expected)=>Atomic(()=>{
        // Keep a tombstone: old evidence must not revert to the legacy manually imported route.
        using var cmd=Cmd("""
            UPDATE auto_feed_subscription SET url='',download=0,stamp=$0,revision='',due=0,status='停止刷新'
            WHERE show=$1 AND season=$2 AND source=$3 AND stamp=$4
            """,Guid.NewGuid().ToString("N"),expected.Show,expected.Season,expected.Source,expected.Key);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("授权已变化，请刷新。");
        Event("AUTO_FEED_REVOKE",$"{expected.Show} S{expected.Season} · {expected.Source}");
        return true;
    });
    bool AutoFeedAllowed(SourceCandidate hit,FeedEntry entry,string revision,DateTimeOffset now){
        if(!Uri.TryCreate(entry.Mp4,UriKind.Absolute,out var media)||!AllowedMediaHost(hit.Source,media))return false;
        var grant=AutoFeeds(hit.Show).SingleOrDefault(x=>x.Source==hit.Source&&x.Season==hit.Season);
        if(grant==null)return !revision.StartsWith("rss:",StringComparison.Ordinal);
        if(!grant.Download||grant.Url==""||grant.Revision==""||grant.Revision!=revision||
           grant.Binding!=AutoBinding(hit)||grant.Due<=now.UtcTicks||grant.Visited>now.UtcTicks)return false;
        var host=new Uri(grant.Url).IdnHost;
        return host==new Uri(entry.Mp4).IdnHost&&!OnlineWatchHolds().Contains(host);
    }
    // Process one authorized feed per batch tick. No per-source timers and no HTTP inside transactions.
    internal async Task<string?> PollAutoFeed((string Intent,long Generation) start,
        Func<HttpMessageHandler> transport,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(start.Intent!="simulation"||Control()!=start||Dispatch().Mode!=WorkMode.Prepare)return null;
        var now=DateTimeOffset.UtcNow;
        var due=AutoFeeds().Where(x=>x.Url!=""&&x.Due<=now.UtcTicks).ToArray();
        if(due.Length==0)return null;
        var active=Shows().Where(s=>s.Tracking&&!IsShowRemoved(s.Id)&&BangumiFor(s.Id) is >0).Select(s=>s.Id).ToHashSet();
        var blocked=FeedPauses().Select(x=>x.Host).Concat(OnlineWatchHolds()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var group in due.Where(x=>active.Contains(x.Show)).GroupBy(x=>(x.Show,x.Season))
                    .OrderBy(g=>g.Min(x=>x.Visited))){
            var pin=PinnedSource(group.Key.Show,group.Key.Season);
            var order=SeasonProviders(group.Key.Show,group.Key.Season).Where(x=>x.Enabled&&(pin==""||pin==x.Id)).ToDictionary(x=>x.Id,x=>x.Rank);
            foreach(var feed in group.Where(x=>order.ContainsKey(x.Source)).OrderBy(x=>order[x.Source])){
                token.ThrowIfCancellationRequested();
                var uri=new Uri(feed.Url);
                if(blocked.Contains(uri.IdnHost)||!CanRunScope("preparation",feed.Show))continue;
                var label=$"{feed.Show} S{feed.Season} · {feed.Source}";
                void Update(string status,int seconds,int failures,string revision=""){
                    Exec("""
                      UPDATE auto_feed_subscription SET status=$0,due=$1,failures=$2,revision=$3,visited=$4
                      WHERE stamp=$5
                      """,status,DateTimeOffset.UtcNow.AddSeconds(seconds).UtcTicks,failures,revision,
                      now.UtcTicks,feed.Key);
                }
                try{
                    var hit=AutoBindingChoice(feed.Show,feed.Season,feed.Source);
                    var prior=CurrentPack(hit);
                    void Verify(){
                        token.ThrowIfCancellationRequested();
                        var owner=ShelfShow(feed.Show,feed.Season);
                        if(Control()!=start||Dispatch().Mode!=WorkMode.Prepare||!owner.Tracking||
                            !CanRunScope("preparation",feed.Show)||AutoBindingChoice(feed.Show,feed.Season,feed.Source)!=hit||
                            AutoBinding(hit)!=feed.Binding||CurrentPack(hit).Revision!=prior.Revision||
                            !AutoFeeds(feed.Show).Any(x=>x.Key==feed.Key&&x.Url==feed.Url&&x.Download==feed.Download)||
                            OnlineWatchHolds().Contains(uri.IdnHost)||FeedPauses().Any(x=>x.Host==uri.IdnHost))
                            throw new InvalidOperationException("订阅授权、来源或运行状态变化。");
                    }
                    FeedReport Save(FeedReport parsed,CancellationToken ct)=>Atomic(()=>{
                        Verify();
                        if(parsed.Status!="ok"||parsed.Entries.Length==0||
                           SourceMatching.Normalize(parsed.Title)!=SourceMatching.Normalize(hit.Title)||
                           parsed.Entries.Any(e=>!FeedMonitor.IsDirectMp4(e.Mp4)||new Uri(e.Mp4).IdnHost!=uri.IdnHost))
                            throw new InvalidDataException("订阅不完整、标题不符或非同域附件。");
                        var episodes=parsed.Entries.Select(x=>x.Episode).ToArray();
                        if(prior.Episodes.Except(episodes).Any()||PackLine(prior.Revision) is {Shift:not 0})
                            throw new InvalidDataException("订阅缺失原集号或存在偏移。");
                        var saved=CommitFeedSnapshot(feed.Source,feed.Show,feed.Season,parsed,ct);
                        if(saved.Status!="ok")throw new InvalidDataException("订阅与历史附件存在冲突。");
                        var revision=feed.Revision!=""&&feed.Revision==prior.Revision?prior.Revision:
                            "rss:"+Guid.NewGuid().ToString("N");
                        Exec("UPDATE source_page SET episodes=$0,revision=$1 WHERE provider=$2 AND show=$3 AND season=$4 AND chosen=$5",
                            JsonSerializer.Serialize(episodes),revision,feed.Source,feed.Show,feed.Season,hit.Link);
                        Update($"可见 {episodes.Length} 集 · 新增 {saved.Added}",900,0,revision);
                        ct.ThrowIfCancellationRequested();
                        return saved;
                    });
                    Verify();
                    // A cancelled/aborted refresh must never extend a stale grant.
                    Update("刷新中",300,feed.Failures);
                    var report=await ReadFeedResponse(feed.Source,feed.Show,feed.Season,uri,true,transport(),token,
                        null,false,TimeProvider.System,Verify,Save).ConfigureAwait(false);
                    if(report.Status=="ok")return $"{label} · 订阅新增 {report.Added} 集。";
                    Update("站点暂停",1800,feed.Failures);
                    return label+" · 站点暂停，等待复核。";
                }catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                catch(Exception e)when(e is IOException or HttpRequestException or InvalidOperationException or
                    InvalidDataException or ArgumentException or OperationCanceledException or TimeoutException){
                    int backoff=Math.Min(3600,60<<Math.Clamp(feed.Failures,0,6));
                    string why=e is InvalidDataException?e.Message:e is InvalidOperationException?"授权或来源状态已变化":"订阅暂时不可用";
                    Update(why,backoff,Math.Min(7,feed.Failures+1));
                    Event("AUTO_FEED_BACKOFF",label+" · "+why);
                    return label+$" · {why} · {backoff/60} 分钟后检查。";
                }
            }
        }
        return null;
    }
}
