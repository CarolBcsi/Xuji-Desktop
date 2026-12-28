namespace Xuji.Core;

public sealed partial class Store {
    internal string FixedWatchSourceNotice(string show,int season){
        var pin=PinnedSource(show,season);
        if(pin=="")return "";
        var source=SourceProviders().FirstOrDefault(p=>p.Id==pin);
        if(source==null)return "本季固定来源已不存在，未自动切换";
        var name=WatchOutcome.Provider(source.Name);
        if(!source.Enabled)return $"本季固定的 {name} 已停用，未自动切换";
        if(!source.DownloadAllowed)return $"本季固定的 {name} 未授权下载，仅查目录";
        if(!WatchSupported(pin))return $"本季固定的 {name} 暂不支持自动下载";
        if(WatchProviderPaused(source)||FeedPauses().Any(x=>x.Source==pin||
            WatchCatalogHost(source) is {} host&&WatchHostPaused([x.Host],host)))
            return $"本季固定的 {name} 已暂停，未自动切换";
        return "";
    }

    // A pin or permission change is meaningful only for the affected shows.
    // Retain site holds, manual pauses, backoff counters and the query floor.
    // Never start a queue or access a site while editing source preferences.
    void WakeChangedSource(string provider,string? show=null,int season=0){
        if(!MigrationTable("online_watch"))return;
        var now=DateTimeOffset.UtcNow;
        var waiting=WatchStatuses().Where(s=>s.Season>0&&s.Due>now&&
            (show!=null?s.Show==show&&s.Season==season:s.Failures>0||s.Status.Contains("本季固定"))&&
            !s.Status.Contains("限频等待",StringComparison.Ordinal)).ToArray();
        if(waiting.Length==0)return;
        var holds=OnlineWatchHolds();
        var paused=FeedPauses();
        var active=SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)&&
            (provider==""||p.Id==provider)&&WatchCatalogHost(p) is {} host&&!WatchHostPaused(holds,host)&&
            !paused.Any(x=>x.Source==p.Id||WatchHostPaused([x.Host],host))).Select(p=>p.Id).ToHashSet();
        if(active.Count==0)return;
        var owners=Shows().Where(x=>x.Tracking&&x.Download&&!IsOfflineSample(x)).ToDictionary(x=>x.Id);
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        int changed=0;
        foreach(var state in waiting){
            var pin=PinnedSource(state.Show,state.Season);
            if(pin!=""&&!active.Contains(pin)||!owners.TryGetValue(state.Show,out var row)||
               !calendar.TryGetValue(state.Subject,out var entry)||WatchSeason(row,entry)!=state.Season||
               !WatchAllowed(row,state.Subject,state.Season))continue;
            var due=now.AddSeconds(2*changed);
            try{
                if(Proof(row.Id) is {} proof&&proof.Season==state.Season&&proof.Subject==state.Subject&&
                   proof.At<=now&&proof.At>due.AddMinutes(-10))due=proof.At.AddMinutes(10);
            }catch(System.Text.Json.JsonException){continue;}
            if(due>=state.Due)continue;
            WatchSave(state with{Due=due,Status="来源设置已更新，等待重新查集"});
            changed++;
        }
        if(changed>0)Event("ONLINE_WATCH_WAKE",$"来源设置已更新，提前查集 {changed} 部");
    }
}
