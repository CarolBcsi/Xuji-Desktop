using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal AnimekoObservation[] AnimekoObservations(ShowRow row,int season,int subject,DateTimeOffset now){
        if(!row.Tracking||subject<=0||season<=0||!MigrationTable("animeko_observation")||
            BangumiFor(row.Id)!=subject||PinnedSource(row.Id,season)!="")return [];
        var found=new List<AnimekoObservation>();
        using var cmd=Cmd("""
            SELECT o.provider,p.name,o.episodes,o.observed,o.due,o.result
            FROM animeko_observation o JOIN source_list p ON p.id=o.provider
            JOIN animeko_rule r ON r.id=o.provider
            WHERE o.show=$0 AND o.season=$1 AND o.subject=$2 AND o.title=$3 AND
                p.enabled=1 AND p.family='Animeko' AND r.state='可查集' ORDER BY p.rank,p.id
            """,row.Id,season,subject,row.Site);
        using var read=cmd.ExecuteReader();
        while(read.Read()){
            long at=read.GetInt64(3),due=read.GetInt64(4);
            if(at<0||at>now.ToUnixTimeSeconds()||due is <=0 or >253402300799)continue;
            int[] numbers=[];
            if(at>=now.AddHours(-8).ToUnixTimeSeconds()&&read.GetString(2) is {Length:>0 and <=32768} value){
                try{
                    if(JsonSerializer.Deserialize<int[]>(value) is {Length:>0 and <=2048} ids&&ids.All(n=>n is >0 and <=99999)
                        &&ids.SequenceEqual(ids.Distinct().Order()))numbers=ids;
                }catch(JsonException){}
            }
            found.Add(new(read.GetString(0),read.GetString(1),numbers,at>0?DateTimeOffset.FromUnixTimeSeconds(at):null,
                DateTimeOffset.FromUnixTimeSeconds(due),read.GetString(5)));
        }
        return found.ToArray();
    }

    internal bool SaveAnimekoObservation(ShowRow row,int season,int subject,(string Intent,long Generation) control,
        SourceProvider provider,AnimekoObservation observation)=>Atomic(()=>{
        if(Control()!=control||control.Intent!="stopped"&&(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)||
           !WatchAllowed(row,subject,season)||ShelfShow(row.Id,season)!=row||PinnedSource(row.Id,season)!=""||
           Ordinal(row,BangumiEntries().SingleOrDefault(x=>x.Id==subject))!=season||
           provider.Subscription is not {Ready:true}||!provider.Enabled||Provider(provider.Id)!=provider||
           observation.Deferred||observation.Source!=provider.Id||observation.Provider!=provider.Name||observation.NextCheckAt==null||
           observation.Episodes.Length>2048||observation.Episodes.Any(n=>n is <=0 or >99999)||
           !observation.Episodes.SequenceEqual(observation.Episodes.Distinct().Order())||
           (observation.Episodes.Length>0)!=observation.ObservedAt.HasValue||
           observation.ObservedAt>DateTimeOffset.UtcNow||observation.ObservedAt>observation.NextCheckAt)return false;
        long at=observation.ObservedAt?.ToUnixTimeSeconds()??0;
        // A single miss does not erase fresh evidence. A title change does.
        Exec("""
            INSERT INTO animeko_observation(provider,show,season,subject,title,episodes,observed,due,result)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
            ON CONFLICT(provider,show,season,subject) DO UPDATE SET
                episodes=CASE WHEN title<>excluded.title OR excluded.observed>=observed THEN excluded.episodes ELSE episodes END,
                observed=CASE WHEN title<>excluded.title THEN excluded.observed ELSE MAX(observed,excluded.observed) END,
                title=excluded.title,due=excluded.due,result=excluded.result
            """,provider.Id,row.Id,season,subject,row.Site,JsonSerializer.Serialize(observation.Episodes),at,
            observation.NextCheckAt.Value.ToUnixTimeSeconds(),observation.Status);
        return true;
    });

    public async Task<AnimekoObservation> ProbeAnimekoAsync(string show,int season,string source,CancellationToken ct,
        HttpMessageHandler? transport=null){
        ct.ThrowIfCancellationRequested();
        var row=ShelfShow(show,season);
        int subject=BangumiFor(show)??0;
        var provider=Provider(source);
        var control=Control();
        var epoch=SourcePolicyEpoch();
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Control()!=control||control.Intent!="stopped"&&(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)||
               subject<=0||!WatchAllowed(row,subject,season)||ShelfShow(show,season)!=row||
               Ordinal(row,BangumiEntries().SingleOrDefault(b=>b.Id==subject))!=season||
               PinnedSource(show,season)!=""||SourcePolicyEpoch()!=epoch||Provider(source)!=provider||
               !provider.Enabled||provider.Subscription is not {Ready:true}||AnimekoHeld(provider))
                throw new InvalidOperationException("请核对追踪、季号、来源启用和站点暂停状态。");
        }
        Guard();
        var now=DateTimeOffset.UtcNow;
        var previous=AnimekoObservations(row,season,subject,now).SingleOrDefault(x=>x.Source==provider.Id);
        if(previous?.NextCheckAt>now)return previous with{Status=previous.Status+" · 最近记录"};
        if(RuntimePaths.TestDirectory!=null&&transport==null)throw new InvalidOperationException("隔离环境未提供目录。");
        using var client=new CatalogClient(transport??new WatchHandler(this,Guard,subscriptionHost:ReviewableSubscriptionHost(provider))){Timeout=Timeout.InfiniteTimeSpan};
        var result=await CheckAnimeko(row,subject,season,provider,Guard,client,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(result.Deferred)return result;
        if(!SaveAnimekoObservation(row,season,subject,control,provider,result))
            throw new InvalidOperationException("来源或追踪已变化，未更新分集记录。");
        return result;
    }
    internal sealed record AnimekoTarget(ShowRow Row,int Subject,int Season,SourceProvider Provider,long Last){
        internal (SourceProvider Site,AnimekoPeer? Peer)[] Alternatives{get;init;}=[];
    }
    internal AnimekoTarget[] AnimekoTargets(DateTimeOffset now,int maxShows=16){
        var sources=SourceProviders();
        var holds=OnlineWatchHolds();
        var pauses=FeedPauses();
        var providers=sources.Where(p=>p.Enabled&&p.Subscription is {Ready:true}&&!AnimekoHeld(p,holds,pauses)&&!AnimekoCooling(p)).ToArray();
        if(providers.Length==0)return [];
        var supported=providers.Select(x=>x.Id).ToHashSet();
        var peers=PeerDirectory(sources,holds,pauses);
        var schedule=BangumiEntries().ToDictionary(x=>x.Id);
        var ids=BoundSubjects();
        var list=new List<AnimekoTarget>();
        foreach(var row in Shows().Where(s=>s.Tracking&&!IsOfflineSample(s))){
            if(!ids.TryGetValue(row.Id,out int subject)||!schedule.TryGetValue(subject,out var entry))continue;
            int season=Ordinal(row,entry);
            if(season<=0||!WatchAllowed(row,subject,season)||PinnedSource(row.Id,season)!="")continue;
            var previous=AnimekoObservations(row,season,subject,now);
            var latest=previous.MaxBy(v=>v.NextCheckAt);
            // Let one source answer first. A good observation lasts six hours.
            // Misses rotate to the next site on a later cycle rather than fan out.
            if(previous.Any(v=>v.Fresh(now)&&v.Episodes.Length>0&&v.NextCheckAt>now))continue;
            var byId=previous.ToDictionary(v=>v.Source);
            var options=OrderedProviders(row.Id,season,sources).Where(p=>supported.Contains(p.Id)&&
                !(byId.GetValueOrDefault(p.Id)?.NextCheckAt>now)).OrderBy(p=>byId.GetValueOrDefault(p.Id)?.NextCheckAt)
                .SkipWhile(p=>peers.TryGetValue(p.Id,out var peer)&&PeerAlreadyObserved(peer,row,subject,season,now))
                .ToArray();
            if(options.Length==0)continue;
            list.Add(new(row,subject,season,options[0],latest?.NextCheckAt?.ToUnixTimeSeconds()??0){
                Alternatives=options.Skip(1).Select(p=>(p,peers.GetValueOrDefault(p.Id))).ToArray()
            });
        }
        return list.OrderBy(x=>x.Last).ThenBy(x=>x.Subject).Take(Math.Clamp(maxShows,1,64)).ToArray();
    }

    internal async Task RunAnimekoCatalogBatch(long generation,CancellationToken ct,Func<HttpMessageHandler>? fixture=null){
        if((fixture==null)!=(RuntimePaths.TestDirectory==null))return;
        bool Connected()=>fixture!=null||WatchNetworkState.Available();
        var control=("simulation",generation);
        if(Control()!=control||Dispatch().Mode!=WorkMode.Prepare||!Connected())return;
        var targets=AnimekoTargets(DateTimeOffset.UtcNow);
        if(targets.Length==0)return;
        int checkedCount=0,observed=0,skipped=0,rerouted=0;
        var unavailable=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var target in targets){
            ct.ThrowIfCancellationRequested();
            if(Control()!=control||Dispatch().Mode!=WorkMode.Prepare||!Connected())break;
            var (row,subject,season,p,_)=target;
            // Never let a single bad endpoint account for the rest of the batch.
            // Switch only untouched shows to the next allowed, unobserved site.
            bool Ready(SourceProvider s)=>!unavailable.ContainsKey(s.Id)&&!AnimekoCooling(s)&&!AnimekoHeld(s);
            if(!Ready(p)){
                var next=target.Alternatives.FirstOrDefault(x=>Ready(x.Site)&&
                    (x.Peer==null||!PeerAlreadyObserved(x.Peer,row,subject,season,DateTimeOffset.UtcNow)));
                if(next.Site==null){skipped++;continue;}
                p=next.Site;
                rerouted++;
            }
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(Control()!=control||!WatchAllowed(row,subject,season)||PinnedSource(row.Id,season)!=""||
                   ShelfShow(row.Id,season)!=row||Dispatch().Mode!=WorkMode.Prepare||Provider(p.Id)!=p)
                    throw new InvalidOperationException("追踪设置已变化，丢弃本次查询。");
            }
            using var client=new CatalogClient(new WatchHandler(this,Guard,fixture?.Invoke(),subscriptionHost:ReviewableSubscriptionHost(p))){Timeout=Timeout.InfiniteTimeSpan};
            var result=await CheckAnimeko(row,subject,season,p,Guard,client,ct,linkPeer:true).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(result.Deferred){skipped++;continue;}
            if(result.ServiceFailure)unavailable.TryAdd(p.Id,p.Name+" "+result.Status);
            if(!SaveAnimekoObservation(row,season,subject,control,p,result))continue;
            checkedCount++;
            if(result.Episodes.Length>0)observed++;
        }
        if(checkedCount+skipped>0)Event("ANIMEKO_CATALOG",$"订阅查集 {checkedCount} 部，已核实 {observed} 部"+
            (rerouted>0?$"，改用可用目录 {rerouted} 部":"")+(skipped>0?$"，暂缓未查 {skipped} 部":"")+
            (unavailable.Count>0?" · "+string.Join("、",unavailable.Values.Take(3)):""));
    }
}
