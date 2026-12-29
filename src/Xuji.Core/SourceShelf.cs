using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Xuji.Core;

public sealed partial record SourceProvider(string Id,string Name,string Family,int Rank,bool Enabled,AnimeProfile? Profile){
    public bool DownloadAllowed {get;init;}
    public string UpstreamVersion {get;init;}="";
    public string UpstreamApi {get;init;}="";
    internal AnimeFlowSearchMap? SearchMap{get;init;}
    public string ActiveSearchVersion=>SearchMap?.Version??"";
    public bool SupportsDownload=>Family!="Animeko";
    public string Format=>IsAnimekoRule?AnimekoFormat:Family=="Animeko"?"蜜柑公开目录 · 仅查集，核对 Bangumi ID":Family=="AnimeFlow"?AnimeFlowFormat:Family=="AniCh"?"标准 / 解码搜索 JSON":"标准结果 JSON";
    public string Active=>Enabled?"已启用":"停用";
}
public sealed record SourceCandidate(string Show,int Season,string Source,string Provider,string Title,string Link,string Verdict,bool Bound){
    public string Binding=>Bound?"已选":"";
}
// Kept out of SourceRoute: a view of today's permissions is not part of a
// persisted route, a comparison key, or evidence of a successful transfer.
internal sealed record DownloadPreview(SourceRoute Visible,string Status,string Candidate){
    // An episode can have a held primary and a usable alternative. Never
    // infer a catalogue hold from a player-only or CDN-only rejection.
    internal string PausedCatalogs {get;init;}="";
    internal bool RefreshRequired {get;init;}
    internal bool WaitingSimplified {get;init;}
}
public sealed record SourceRoute(string Show,int Season,int Episode,string Source,string Provider,string Title,string Revision,int Alternatives,bool Attachment){
    // Absent on legacy/single-route jobs: keep their serialized receipt keys stable.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchPolicy{get;internal init;}
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EditionRule? Edition{get;internal init;}
    public string Line{get;init;}="";
    public int Original{get;init;}
    public string OriginalLabel=>Original>0?Original.ToString():"—";
    public string Kind=>Attachment?"已见附件 · 未下载":"仅观察";
}

public sealed partial class Store {
    internal static string FlowId(string name)=>"AF"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())))[..16];
    void InitShelf(){
        if(MigrationTable("source_list")&&MigrationTable("source_page")&&MigrationTable("source_pin")&&MigrationTable("mikan_observation")){
            using var q=Cmd("SELECT count(*) FROM source_list WHERE EXISTS(SELECT 1 FROM source_list WHERE id=$0 AND family='Animeko')",MikanId);
            if(Convert.ToInt32(q.ExecuteScalar())>=AnimeFlowProfiles.KnownNames.Length+3)return;
        }
        Exec("""
          CREATE TABLE IF NOT EXISTS source_list(id TEXT PRIMARY KEY,name TEXT NOT NULL,family TEXT NOT NULL,
            rank INTEGER NOT NULL,enabled INTEGER NOT NULL,profile TEXT NOT NULL);
          CREATE TABLE IF NOT EXISTS source_page(provider TEXT,show TEXT,season INTEGER,hits TEXT NOT NULL,
            chosen TEXT NOT NULL DEFAULT '',episodes TEXT NOT NULL DEFAULT '[]',revision TEXT NOT NULL DEFAULT '',
            PRIMARY KEY(provider,show,season));
          CREATE TABLE IF NOT EXISTS source_pin(show TEXT,season INTEGER,provider TEXT,PRIMARY KEY(show,season));
          """);
        int i=0;
        foreach(var name in AnimeFlowProfiles.KnownNames)
            Exec("INSERT OR IGNORE INTO source_list VALUES($0,$1,'AnimeFlow',$2,1,'')",FlowId(name),name,++i);
        Exec("INSERT OR IGNORE INTO source_list VALUES('FSDM','原站 FSDM','原站',0,1,''),('AniCh','AniCh 备选','AniCh',2000,1,'')");
        InitMikanCatalog();
    }
    void ShelfStopped(){
        if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再调整来源与追踪配置。");
    }
    SourceProvider[] StoredSourceProviders(){
        InitShelf();
        var grants=new Dictionary<string,bool>(StringComparer.Ordinal);
        if(MigrationTable("source_download_grant")){
            using var lookup=Cmd("SELECT provider,allowed FROM source_download_grant");
            using var scan=lookup.ExecuteReader();
            while(scan.Read())grants.Add(scan.GetString(0),scan.GetInt32(1)==1);
        }
        var rows=new List<SourceProvider>();
        using(var q=Cmd("SELECT * FROM source_list ORDER BY rank,id"))
        using(var r=q.ExecuteReader())
            while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetBoolean(4),
                r.GetString(2)=="Animeko"?null:r.GetString(5)==""?AnimeFlowProfiles.OfflineLayout(r.GetString(1)):JsonSerializer.Deserialize<AnimeProfile>(r.GetString(5))));
        var animeko=ReadAnimekoRules();
        var upstream=ReadAnimeFlowDirectory();
        var application=ReadAnimeFlowApplicationVersions();
        var maps=ReadAnimeFlowSearchMaps();
        return rows.Select(p=>{
            if(p.IsAnimekoRule&&animeko.TryGetValue(p.Id,out var rule))
                return p with{Subscription=rule,UpstreamVersion=rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)};
            var tracked=upstream.GetValueOrDefault(p.Id);
            var app=application?.GetValueOrDefault(p.Id)??default;
            return p with{DownloadAllowed=p.SupportsDownload&&grants.GetValueOrDefault(p.Id,PrimaryDownloadProvider(p)),
                UpstreamVersion=tracked.Current?tracked.Version:"",UpstreamApi=tracked.Current?tracked.Api:"",
                AppSourceVersion=application==null||p.Family!="AnimeFlow"?null:app.Current?app.Version:"",AppSourceCompatible=app.Current?app.Compatible:null,
                RetainedUpstreamVersion=tracked.Current||app.Current?"":tracked.Version??app.Version??"",SearchMap=maps?.GetValueOrDefault(p.Id)};
        }).ToArray();
    }
    /// <summary>Publishes inert upstream directory entries in the source list; unknown sources remain disabled and unauthorized.</summary>
    public int RefreshAnimeFlowDirectory(AnimeFlowUpstreamItem[] items)=>Atomic(()=>{
        ShelfStopped();
        int count=RegisterAnimeFlowDirectory(items);
        UpdateSourcePoolAfterSync();
        return count;
    });
    int RegisterAnimeFlowDirectory(AnimeFlowUpstreamItem[] items,bool appendOnly=false,AnimeFlowApplicationItem[]? application=null){
        if(items is null||items.Length is 0 or >64||items.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=items.Length)
            throw new InvalidDataException("AnimeFlow 来源目录为空、重复或超过上限。");
        var all=SourceProviders().ToList();
        bool preserveFactoryOrder=appendOnly&&LegacyFactoryOrder(StoredSourceProviders());
        Exec("CREATE TABLE IF NOT EXISTS animeflow_source_directory(id TEXT PRIMARY KEY,version TEXT NOT NULL,api TEXT NOT NULL,update_time INTEGER NOT NULL,sha256 TEXT NOT NULL)");
        Exec("CREATE TABLE IF NOT EXISTS source_download_grant(provider TEXT PRIMARY KEY,allowed INTEGER NOT NULL CHECK(allowed IN (0,1)))");
        int added=0,changed=0;
        string Register(string name){
            string id=FlowId(name);
            if(all.All(x=>x.Id!=id)){
                if(all.Count>=160)throw new InvalidDataException("来源数量超过上限");
                int at=appendOnly?all.Count:all.FindLastIndex(x=>x.Family=="AnimeFlow")+1;
                all.Insert(at,new SourceProvider(id,name,"AnimeFlow",0,false,null));
                Exec("INSERT INTO source_list SELECT $0,$1,'AnimeFlow',coalesce(max(rank),0)+1,0,'' FROM source_list",id,name);
                Exec("INSERT OR IGNORE INTO source_download_grant VALUES($0,0)",id);
                added++;
            }
            return id;
        }
        foreach(var item in items){
            if(string.IsNullOrWhiteSpace(item.Name)||item.Name.Length>96||item.Name.Any(char.IsControl)||
                string.IsNullOrWhiteSpace(item.Version)||item.Version.Length>32||!AnimeFlowUpstreamTracker.DirectoryApi(item.Api)||
                item.Path.Length is 0 or >85||item.Path.Contains("..",StringComparison.Ordinal)||item.Sha256.Length!=64)
                throw new InvalidDataException("AnimeFlow 来源目录条目无效。");
            string id=Register(item.Name);
            using var existing=Cmd("SELECT 1 FROM animeflow_source_directory WHERE id=$0 AND version=$1 AND api=$2 AND update_time=$3 AND sha256=$4",id,item.Version,item.Api,item.UpdateTime,item.Sha256);
            if(existing.ExecuteScalar()==null){
                Exec("INSERT OR REPLACE INTO animeflow_source_directory VALUES($0,$1,$2,$3,$4)",id,item.Version,item.Api,item.UpdateTime,item.Sha256);
                changed++;
            }
        }
        SaveAnimeFlowMembership(items);
        if(application!=null){
            foreach(var item in application)Register(item.Name);
            SaveAnimeFlowApplication(application);
        }
        if(added>0&&(!appendOnly||preserveFactoryOrder))RankSources(all);
        if(added>0||changed>0)Event("ANIMEFLOW_DIRECTORY",$"已显示 {items.Length} 个上游来源；新增 {added} 个，未适配来源保持停用且禁止下载");
        return added;
    }
    public bool SourceDownloadAllowed(string source)=>SourceProviders().Any(p=>p.Id==source&&p.Enabled&&p.DownloadAllowed);
    public void SetSourceDownload(string id,bool allow)=>Atomic(()=>{
        ShelfStopped();
        var provider=Provider(id);
        if(allow&&!provider.SupportsDownload)
            throw new InvalidOperationException("此来源仅核对更新进度，无可下载的正片。");
        if(allow&&provider.Family=="AnimeFlow"&&provider.Profile==null)
            throw new InvalidOperationException("此 AnimeFlow 来源尚未适配搜索与线路，不能开启下载授权。");
        RememberSourceSwitch(id,"download",allow);
        if(provider.DownloadAllowed==allow)return false;
        WriteSourceDownload(id,allow);
        return true;
    });
    void WriteSourceDownload(string id,bool allow){
        Exec("CREATE TABLE IF NOT EXISTS source_download_grant(provider TEXT PRIMARY KEY,allowed INTEGER NOT NULL CHECK(allowed IN (0,1)))");
        Exec("INSERT OR REPLACE INTO source_download_grant VALUES($0,$1)",id,allow);
        Event("SOURCE_DOWNLOAD",id+(allow?" · 允许下载":" · 禁止下载"));
        if(allow)WakeChangedSource(id);
    }
    SourceProvider Provider(string id)=>SourceProviders().SingleOrDefault(x=>x.Id==id)??throw new ArgumentException("来源不存在");
    public int ImportAnimeProfiles(string json){
        var rules=AnimeFlowProfiles.Parse(json);
        return Atomic(()=>{
            ShelfStopped();
            var all=SourceProviders().ToList();
            foreach(var p in rules){
                string id=FlowId(p.Name);
                var previous=all.FirstOrDefault(x=>x.Id==id);
                if(previous?.Profile==p)continue;
                if(previous==null){
                    if(all.Count>=160)throw new InvalidDataException("来源数量超过上限");
                    // Keep the primary site ahead of newly added AnimeFlow profiles.
                    int at=all.FindLastIndex(x=>x.Family=="AnimeFlow")+1;
                    all.Insert(at,new(id,p.Name,"AnimeFlow",0,true,p));
                    Exec("INSERT INTO source_list VALUES($0,$1,'AnimeFlow',0,1,'')",id,p.Name);
                }
                Exec("UPDATE source_list SET profile=$0,name=$1 WHERE id=$2",JsonSerializer.Serialize(p),p.Name,id);
                if(MigrationTable("source_download_grant"))
                    Exec("INSERT OR REPLACE INTO source_download_grant VALUES($0,0)",id);
                Exec("DELETE FROM source_page WHERE provider=$0",id);
            }
            RankSources(all);
            Event("SOURCE_RULES",$"已读取 {rules.Length} 份搜索规则");
            return rules.Length;
        });
    }
    void RankSources(List<SourceProvider> all){
        for(int i=0;i<all.Count;i++)Exec("UPDATE source_list SET rank=$0 WHERE id=$1",i+1,all[i].Id);
    }
    public void MoveSource(string id,int delta)=>Atomic(()=>{
        ShelfStopped();
        var all=SourceProviders().ToList();
        int i=all.FindIndex(x=>x.Id==id);
        if(i<0||delta is not (-1 or 1))throw new ArgumentException("请选择来源并逐项移动");
        if(i+delta<0||i+delta>=all.Count)return false;
        (all[i],all[i+delta])=(all[i+delta],all[i]);
        RankSources(all);
        Event("SOURCE_ORDER",id+" · "+(i+delta+1));return true;
    });
    public void EnableSource(string id,bool enabled)=>Atomic(()=>{
        ShelfStopped();
        var provider=Provider(id);
        if(enabled&&provider.IsAnimekoRule&&!provider.CanLookup)
            throw new InvalidOperationException("Animeko 此条订阅不可用 · "+provider.SubscriptionState);
        if(enabled&&provider.Family=="AnimeFlow"&&provider.Profile==null)
            throw new InvalidOperationException("此 AnimeFlow 来源尚未适配搜索规则，暂不能启用。");
        RememberSourceSwitch(id,"search",enabled);
        if(provider.Enabled==enabled)return false;
        Exec("UPDATE source_list SET enabled=$0 WHERE id=$1",enabled,id);
        Event("SOURCE_ENABLE",id+" · "+(enabled?"启用":"停用"));
        if(enabled)WakeChangedSource(id);
        return true;
    });
    ShowRow ShelfShow(string show,int season){
        if(season is <1 or >9999)throw new ArgumentException("季号须为 1–9999");
        var row=Shows().SingleOrDefault(x=>x.Id==show);
        if(row==null||IsShowRemoved(show))throw new ArgumentException("请选择活动番库条目");
        return row;
    }
    public void PinSource(string show,int season,string id)=>Atomic(()=>{
        ShelfStopped();ShelfShow(show,season);InitShelf();
        if(id!=""&&!Provider(id).SupportsDownload)throw new InvalidOperationException("目录仅作更新参考，不能固定为收片来源。");
        if(id!=""&&!Provider(id).Enabled)throw new InvalidOperationException("请先启用该来源");
        if(PinnedSource(show,season)==id)return false;
        Exec("INSERT OR REPLACE INTO source_pin VALUES($0,$1,$2)",show,season,id);
        Event("SOURCE_PIN",$"{show} S{season} · {(id==""?"按优先顺序":id)}");
        WakeChangedSource(id,show,season);
        return true;
    });
    long SourcePolicyEpoch(){
        using var query=Cmd("""
            SELECT coalesce(max(id),0) FROM events WHERE kind IN (
                'EDITION_RULE','EPISODE_SUBSCRIPTION','ROUTE_ORDER','SOURCE_ORDER','SOURCE_ENABLE','SOURCE_PIN','SOURCE_RULES','SCOPE_PAUSE',
                'FEED_PAUSED','FEED_RESUMED','BANGUMI_IMPORT','SOURCE_DOWNLOAD','PLAYBACK_CAPTION')
            """);
        return (long)query.ExecuteScalar()!;
    }
    public string PinnedSource(string show,int season){
        InitShelf();
        using var q=Cmd("SELECT provider FROM source_pin WHERE show=$0 AND season=$1",show,season);
        return q.ExecuteScalar() as string??"";
    }
    public int ImportSourcePage(string id,string show,int season,string content){
        var p=Provider(id);
        if(!p.Enabled)throw new InvalidOperationException("来源已停用");
        if(!p.SupportsDownload)throw new InvalidOperationException("此目录按 Bangumi 条目核对，不导入下载规则。");
        var hits=ReadSourceHits(p,content);
        return Atomic(()=>{
            ShelfStopped();ShelfShow(show,season);
            if(p!=Provider(id))throw new InvalidOperationException("来源已变化，请重新导入");
            SaveSourceHits(id,show,season,hits);
            return hits.Length;
        });
    }
    internal static AnimeSearchHit[] ReadSourceHits(SourceProvider p,string content){
        var hits=p.Family=="AnimeFlow"
            ?ReadAnimeFlowResults(p,content)
            :p.Id=="AniCh"&&content.TrimStart('\uFEFF').TrimStart().StartsWith('{')
                ?AniChSnapshots.Search(content):SourcePage.Parse(content);
        if(hits.Length>500)throw new InvalidDataException("请将搜索结果限制在 500 条以内。");
        return hits;
    }
    void SaveSourceHits(string id,string show,int season,AnimeSearchHit[] hits){
            // Do not transfer a confirmed binding to a changed result with the same URL.
            var keep=SourceCandidates(show,season).FirstOrDefault(x=>x.Source==id&&x.Bound);
            if(keep==null||!hits.Contains(new(keep.Title,keep.Link)))
                Exec("DELETE FROM source_page WHERE provider=$0 AND show=$1 AND season=$2",id,show,season);
            Exec("""
                INSERT INTO source_page(provider,show,season,hits) VALUES($0,$1,$2,$3)
                ON CONFLICT(provider,show,season) DO UPDATE SET hits=excluded.hits
                """,id,show,season,JsonSerializer.Serialize(hits));
    }
    (string[] Names,int Year) CandidateNames(string show,int season){
        var row=ShelfShow(show,season);
        var subject=BangumiFor(show);
        var bgm=subject.HasValue?BangumiEntries().SingleOrDefault(x=>x.Id==subject):null;
        string[] names=new[]{row.Site,row.Local,bgm?.Name??"",bgm?.Chinese??""}
            .Concat(AliasNames(row.Aliases)).Concat(AliasNames(row.Aliases,"localAliases")).Where(x=>x!="").Distinct().ToArray();
        return (names,bgm?.Year??0);
    }
    public SourceCandidate[] SourceCandidates(string show,int season,string keyword=""){
        var (names,year)=CandidateNames(show,season);
        var rows=new List<SourceCandidate>();
        string key=SourceMatching.Normalize(keyword);
        foreach(var p in SeasonProviders(show,season).Where(x=>x.Enabled)){
            using var q=Cmd("SELECT hits,chosen FROM source_page WHERE provider=$0 AND show=$1 AND season=$2",p.Id,show,season);
            using var r=q.ExecuteReader();
            if(!r.Read())continue;
            var hits=JsonSerializer.Deserialize<AnimeSearchHit[]>(r.GetString(0))!;
            var labels=SourceMatching.ClassifyAll(hits.Select(x=>x.Title).ToArray(),names,season,year);
            for(int i=0;i<hits.Length;i++){
                var h=hits[i];
                if(key!=""&&!SourceMatching.Normalize(h.Title).Contains(key,StringComparison.Ordinal))continue;
                rows.Add(new(show,season,p.Id,p.Name,h.Title,h.Link,labels[i],r.GetString(1)==h.Link));
            }
        }
        return rows.ToArray();
    }
    public void BindSource(SourceCandidate hit,bool bind)=>Atomic(()=>{
        ShelfStopped();
        if(!SourceCandidates(hit.Show,hit.Season).Contains(hit))throw new InvalidOperationException("候选已变化，请刷新");
        if(bind&&hit.Verdict is not ("精确" or "待确认"))throw new InvalidOperationException("标题或季年不符，请核对原名单和别名");
        if(hit.Bound==bind)return false;
        Exec("UPDATE source_page SET chosen=$0,episodes='[]',revision='' WHERE provider=$1 AND show=$2 AND season=$3",
            bind?hit.Link:"",hit.Source,hit.Show,hit.Season);
        Event("SOURCE_BIND",$"{hit.Show} S{hit.Season} · {hit.Provider} · {(bind?"选定":"解除")}");
        return true;
    });
    public FeedReport ImportSourceEpisodes(SourceCandidate hit,string data,bool authorized){
        if(!hit.Bound||hit.Verdict is not ("精确" or "待确认"))throw new InvalidOperationException("请先核准此源中的番名");
        var report=FeedMonitor.Parse(hit.Source,hit.Show,hit.Season,data,authorized);
        return Atomic(()=>{
            ShelfStopped();
            if(!SourceCandidates(hit.Show,hit.Season).Contains(hit))throw new InvalidOperationException("候选已变化，请重新选择");
            if(report.Status=="ok"&&SourceMatching.Normalize(report.Title)!=SourceMatching.Normalize(hit.Title))
                report=new("invalid","订阅标题必须与已核准的候选标题一致。","",0,[]);
            if(report.Status=="ok")report=CommitFeedSnapshot(hit.Source,hit.Show,hit.Season,report,default);
            // A partial or failed update invalidates current choices, not historical observations.
            var current=report.Status=="ok"?report.Entries.Select(e=>e.Episode).ToArray():Array.Empty<int>();
            Exec("UPDATE source_page SET episodes=$0,revision=$1 WHERE provider=$2 AND show=$3 AND season=$4",
                JsonSerializer.Serialize(current),Guid.NewGuid().ToString("N"),hit.Source,hit.Show,hit.Season);
            return report;
        });
    }
    public SourceRoute[] SourceRoutes(string show,int season)=>SourceOptions(show,season)
        .GroupBy(x=>x.Episode).OrderBy(g=>g.Key).Select(g=>g.First() with{Alternatives=g.Count()-1}).ToArray();
    public SourceRoute[] SourceOptions(string show,int season)=>
        ApplyEdition(RawSourceOptions(show,season),CurrentEdition(show,season));
    internal string DownloadRestriction(SourceProvider p)=>DownloadRestriction(p,null);
    internal string DownloadRestriction(SourceProvider p,IReadOnlyCollection<string>? heldHosts)=>!p.Enabled?"已停用":
        !p.DownloadAllowed?"仅搜索":!WatchSupported(p.Id)?"未适配自动下载":
        (heldHosts==null?WatchProviderPaused(p):WatchCatalogHost(p) is {} host&&WatchHostPaused(heldHosts,host))?"站点暂停待复核":"";

    // Project the visible search route and the first permitted playback candidate
    // separately. Do not consult the network, probe files, claim jobs, or replace
    // the search route used for manual playback and the offline attachment tools.
    internal DownloadPreview[] PreviewDownloads(string show,int season){
        DownloadPreview[] preview=[];
        ReadHome(()=>preview=ReadDownloadPreview(show,season));
        return preview;
    }
    DownloadPreview[] ReadDownloadPreview(string show,int season,IReadOnlyCollection<string>? heldHosts=null,
        Func<SourceRoute,bool>? current=null,EpisodeSourceProbe? probe=null){
        var options=SourceOptions(show,season);
        if(probe!=null)options=options.Where(r=>r.Episode==probe.Episode).ToArray();
        if(options.Length==0)return [];
        var owner=ShelfShow(show,season);
        var subject=BangumiFor(show);
        var entry=BangumiEntries().FirstOrDefault(x=>x.Id==subject);
        var reason=!owner.Download?"本番未开下载":entry==null?"待关联 Bangumi":
            WatchSeason(owner,entry)!=season?"季号待核对":!WatchAllowed(owner,entry.Id,season)?"本番已暂停":"";
        var holds=heldHosts??OnlineWatchHolds();
        var providers=SeasonProviders(show,season);
        var access=providers.ToDictionary(x=>x.Id,x=>DownloadRestriction(x,holds));
        var exact=SourceCandidates(show,season).Where(x=>x.Bound&&x.Verdict=="精确").Select(x=>x.Source).ToHashSet();
        var rule=ReceptionRule(show,season);
        var review=ReviewBlocks().Where(x=>x.Show==show&&x.Season==season).Select(x=>x.Episode).ToHashSet();
        var edition=CurrentEdition(show,season);
        var captions=new Dictionary<(string Source,string Line),EditionMark>();
        EditionMark Caption(SourceRoute route){
            var key=(route.Source,route.Line);
            if(!captions.TryGetValue(key,out var mark))captions[key]=mark=PlaybackMark(route);
            return mark;
        }
        var now=DateTimeOffset.UtcNow;
        var declared=ProgrammeTotal(owner,subject??0,season,now).Total;
        var window=new EpisodeWindow(PriorSchedule(show,subject??0,season),
            DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime));
        string Restriction(SourceRoute route,NativeRepairItem? repair){
            var gate=access[route.Source];
            if(gate!="")return gate;
            if(!exact.Contains(route.Source))return "匹配待确认";
            if(route.Attachment)return "走附件队列";
            if(route.Original<=0)return "待联网读集";
            if(reason!="")return reason;
            if(!window.Allows(route.Episode))return "排期待核";
            if(route.Episode>declared)return "超过同季核实集数";
            if(!rule.Includes(route.Episode))return "本集已跳过";
            if(review.Contains(route.Episode)||repair is {Ready:false})return "本集待复核";
            if(WatchHostPaused(holds,WatchHost(route)))return current==null?"站点暂停待复核":"播放线路暂停";
            var mark=Caption(route);
            if(!CanStageLine(route.Source,mark)||!edition.Accepts(mark))
                return mark.Language=="未知"?"字幕待核对":"字幕版本不符";
            return "";
        }
        int? pending=null;
        return options.GroupBy(x=>x.Episode).OrderBy(g=>g.Key).Select(g=>{
            var repair=ReadRepair(show,season,g.Key);
            var choices=g.Select(r=>(Route:r,Reason:Restriction(r,repair))).ToArray();
            var first=choices[0];
            var candidate=choices.Where(x=>x.Reason=="").Select(x=>x.Route)
                .OrderBy(r=>InspectionRank(Caption(r)))
                .FirstOrDefault(r=>current==null||current(r));
            bool wait=candidate!=null&&Caption(candidate).Language=="繁中"&&entry!=null&&
                (pending??=PendingSimplifiedSearch(owner,entry.Id,season))>0&&AwaitSimplified(owner,entry.Id,season,g.Key,now,false);
            if(probe!=null){
                foreach(var (route,restriction) in choices){
                    string blocked=restriction==""&&current!=null&&!current(route)?"需更新分集":restriction;
                    probe.Conditions[route.Source]=blocked;
                    if(blocked=="")probe.Ranks[route.Source]=InspectionRank(Caption(route));
                    else if(blocked=="播放线路暂停")probe.HeldHosts[route.Source]=WatchHost(route);
                    else if(blocked=="站点暂停待复核"&&WatchCatalogHost(providers.First(p=>p.Id==route.Source)) is {} host)
                        probe.HeldHosts[route.Source]=host;
                }
                probe.Preferred=candidate?.Source;
            }
            return new DownloadPreview(first.Route with{Alternatives=choices.Length-1},
                wait?$"繁中候补，先查简中（最多 {CaptionWaitMinutes} 分钟）":
                    first.Reason!=""?first.Reason:first.Route.Source=="AniCh"?"逐集核对字幕":Caption(first.Route).Language=="未知"?"需核实实片字幕":"已授权 · 待验片",
                wait?"":candidate?.Provider??""){
                WaitingSimplified=wait,
                RefreshRequired=current!=null&&candidate==null&&choices.Any(x=>x.Reason==""),
                PausedCatalogs=current==null||candidate!=null?"":string.Join("、",choices
                    .Where(x=>x.Reason=="站点暂停待复核"&&exact.Contains(x.Route.Source)&&!x.Route.Attachment)
                    .Select(x=>WatchOutcome.Provider(x.Route.Provider)).Distinct())
            };
        }).ToArray();
    }
    SourceRoute[] RawSourceOptions(string show,int season,EpisodeSourceProbe? probe=null,bool exactOnly=false){
        if(!ShelfShow(show,season).Tracking)return [];
        var pin=PinnedSource(show,season);
        var blocked=FeedPauses();
        var available=FeedObservations().Where(x=>x.Show==show&&x.Season==season).ToLookup(x=>x.Source);
        var rows=new List<SourceRoute>();
        foreach(var item in SourceCandidates(show,season).Where(x=>x.Bound&&(pin==""||pin==x.Source)&&
                (x.Verdict=="精确"||!exactOnly&&x.Verdict=="待确认"))){
            if(blocked.Any(x=>x.Source==item.Source))continue;
            using var q=Cmd("SELECT episodes,revision FROM source_page WHERE provider=$0 AND show=$1 AND season=$2 AND chosen=$3",
                item.Source,show,season,item.Link);
            using var r=q.ExecuteReader();
            if(!r.Read())continue;
            var seen=JsonSerializer.Deserialize<int[]>(r.GetString(0))!.ToHashSet();
            var rev=r.GetString(1);
            if(rev.StartsWith("map:",StringComparison.Ordinal)){
                if(PackLine(rev) is {} map&&map.Work==item.Link){
                    var lines=EpisodeLines(rev);
                    foreach(int n in seen){
                        string line=lines.GetValueOrDefault(n,map.Line);
                        if(!PlaybackLineBlocklist.Listed(item.Source,line))
                            rows.Add(new(show,season,n,item.Source,item.Provider,item.Title,rev,0,false){Line=line,Original=n-map.Shift});
                        else if(probe?.Episode==n)probe.Conditions[item.Source]="线路已屏蔽";
                    }
                }
                continue;
            }
            foreach(var e in available[item.Source].Where(x=>seen.Contains(x.Episode))){
                if(PlaybackLineBlocklist.ListedLink(item.Source,e.Mp4)){
                    if(probe?.Episode==e.Episode)probe.Conditions[item.Source]="附件线路已屏蔽";
                    continue;
                }
                if(e.Mp4!=""&&blocked.Any(x=>x.Host.Equals(new Uri(e.Mp4).Host,StringComparison.OrdinalIgnoreCase))){
                    if(probe?.Episode==e.Episode)probe.Conditions[item.Source]="附件站点暂停";
                    continue;
                }
                // Only the internal raw projection borrows Line for a feed episode's title.
                // ApplyEdition restores the canonical empty attachment line before persistence.
                rows.Add(new(show,season,e.Episode,e.Source,item.Provider,item.Title,rev,0,e.Mp4!=""){Line=e.Mp4!=""?e.Title:""});
            }
        }
        return rows.ToArray();
    }
    public long QueueSourceSample(SourceRoute route,string file,string tail){
        void CheckRoute(){
            if(!SourceRoutes(route.Show,route.Season).Contains(route))
                throw new InvalidOperationException("来源或分集已变化，请重新核对");
        }
        CheckRoute();
        file=CheckedShelfFile(file);tail=CheckedShelfFile(tail);
        var gaps=DiscoveryQueue(DateTimeOffset.UtcNow).Where(g=>g.Id==route.Show&&g.Season==route.Season&&g.Episode==route.Episode).ToArray();
        if(gaps.Length!=1)throw new InvalidOperationException("需有唯一的可信缺集记录并开启离线接收；仅观察不能入队。");
        var gap=gaps.Single();
        var ticket=CheckArrival(gap);
        return CommitIntake(gap,file,tail,false,ticket.Generation,ticket:ticket,onInsert:job=>{
            CheckRoute();
            InitRouteProof();
            Exec("INSERT INTO shelf_receipt(inbox,route,intake) VALUES($0,$1,$2)",-job,JsonSerializer.Serialize(route),job);
            Event("SOURCE_SAMPLE",$"本机人工配对 #{job} · {route.Source} / {route.Show} S{route.Season} E{route.Episode}");
        });
    }
}
