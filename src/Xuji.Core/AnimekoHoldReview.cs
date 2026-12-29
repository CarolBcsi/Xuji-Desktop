using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Only a uniquely owned, installed, public metadata host. A provider
    // shared with a player, another adapter or a download route stays on
    // its original review path.
    static bool PublicSubscription(SourceProvider p,string host)=>
        p.IsAnimekoRule&&!p.SupportsDownload&&p.Subscription is {Ready:true} rule&&rule.Id==p.Id&&
        rule.Type is "rss" or "web-selector" or "json-api"&&rule.Host==host&&rule.DetailHost==host&&
        AnimekoRule.Allowed(rule.SearchUrl("test"),host);
    SourceProvider[] CatalogOwners(string host){
        var providers=SourceProviders();
        var routes=providers.Where(p=>p.SupportsDownload&&WatchCatalogHost(p)==host).Take(2).ToArray();
        if(routes.Length!=0)return routes;
        var subscriptions=providers.Where(p=>p.IsAnimekoRule&&p.Subscription is {} rule&&
            (rule.Host==host||rule.DetailHost==host)).Take(2).ToArray();
        return subscriptions is [var single]&&PublicSubscription(single,host)?subscriptions:[];
    }
    string? ReviewableSubscriptionHost(SourceProvider subscription)=>
        subscription.Subscription is {Ready:true} rule&&PublicSubscription(subscription,rule.Host)&&
        CatalogOwners(rule.Host) is [var only]&&only.Id==subscription.Id?rule.Host:null;
    bool AllowedCatalogOwner(SourceProvider p,string host)=>p.Enabled&&
        (p.SupportsDownload?p.DownloadAllowed&&WatchSupported(p.Id):PublicSubscription(p,host));

    // Migrate only the old tracker generation's exact structured metadata
    // failure. A media hold, generic event, simultaneous hosts or a later
    // authentication challenge is never sufficient by itself.
    void PreparePriorSubscriptions(long now){
        using var marker=Cmd("INSERT OR IGNORE INTO online_watch_review_turn VALUES(2,$0)",now);
        if(marker.ExecuteNonQuery()!=1||!MigrationTable("animeko_observation")||!MigrationTable("events"))return;
        var old=new List<(string Host,long Since,string Provider)>();
        using(var q=Cmd("""
            SELECT h.host,h.since,a.provider FROM online_watch_hold h
            JOIN online_watch_probe p ON p.host=h.host AND p.since=h.since AND p.due=h.since+3601
            JOIN online_watch_review_turn t ON t.id=0 AND h.since<t.due AND t.due<=$0
            JOIN animeko_observation a ON a.due=h.since+3600 AND a.result='来源暂停'
                AND a.observed=0 AND a.episodes='[]' AND a.season>0 AND a.subject>0
            WHERE h.since>0 AND h.since<=$0-3600 AND h.since>=$0-604800
            AND EXISTS(SELECT 1 FROM events e WHERE e.kind='ONLINE_WATCH_HOLD' AND
                e.detail IN (h.host||' · HTTP 403',h.host||' · HTTP 456') AND
                CAST(strftime('%s',e.at) AS INTEGER) BETWEEN h.since AND h.since+1)
            AND NOT EXISTS(SELECT 1 FROM online_watch_catalog_limit c WHERE c.host=h.host)
            AND NOT EXISTS(SELECT 1 FROM online_watch_public_review c WHERE c.host=h.host)
            """,now))
        using(var read=q.ExecuteReader())
            while(read.Read())old.Add((read.GetString(0),read.GetInt64(1),read.GetString(2)));
        foreach(var (host,since,provider) in old.Distinct()){
            if(ConflictingReviewHold(host))continue;
            try{
                var source=ReviewProvider(host);
                if(source.Id!=provider||!PublicSubscription(source,host))continue;
                _=ReviewTarget(source);
                GrantCatalogPermit(host,since,provider,true,0);
            }catch(Exception ex)when(BatchSiteFailure(ex)){}
        }
    }

    // ReviewLookup permits exactly one request. No episode page, media,
    // enclosure, peer catalogue, access token or follow-up is needed.
    static async Task<AnimeSearchHit[]> ReadSubscriptionReview(HttpClient client,AnimekoRule rule,string keyword,
        string[] names,int season,int year,CancellationToken ct){
        if(rule.SearchUrl(keyword) is not {} search||!AnimekoRule.Allowed(search,rule.Host))
            throw new InvalidDataException("查集入口变化，保留暂停。");
        try{
            if(rule.Type=="rss"){
                var aliases=names.Where(n=>SourceMatching.Classify(n,names,season,year)=="精确").ToArray();
                if(aliases.Length==0||season>1&&!aliases.Any(n=>SourceMatching.Parse(n).Season==season))
                    throw new InvalidDataException("订阅名称和季号待核。");
                var xml=await ReadAnimekoFeed(client,search,ct).ConfigureAwait(false);
                RejectLoginPage(xml);
                if(AnimekoFeeds.Parse(xml,aliases,season,year).Length==0)return [];
                return [new(aliases[0],rule.Id)];
            }
            using var config=rule.Type=="web-selector"?JsonDocument.Parse(rule.Config):null;
            bool json=config==null||config.RootElement.GetProperty("subjectFormatId").GetString()=="json-path-indexed";
            var body=await ReadLookupAsync(client,search,json,ct).ConfigureAwait(false);
            RejectLoginPage(body);
            RejectVerificationPage(body);
            var hits=config==null?AnimekoApi.Search(rule,body):AnimekoSelectors.Search(config.RootElement,search,body);
            if(hits.Any(h=>!Uri.TryCreate(h.Link,UriKind.Absolute,out var url)||!AnimekoRule.Allowed(url,rule.DetailHost)))
                throw new InvalidDataException("目录链接与核准站点不一致。");
            return hits;
        }catch(Exception e)when(e is JsonException or System.Xml.XmlException or KeyNotFoundException or
            ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException){
            throw new InvalidDataException("目录格式未核实。");
        }
    }
}
