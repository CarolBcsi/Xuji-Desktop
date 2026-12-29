using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    string[] LocalOrder(string show,int season){
        if(!MigrationTable("route_order"))return [];
        using var q=Cmd("SELECT providers FROM route_order WHERE show=$0 AND season=$1",show,season);
        var raw=q.ExecuteScalar();
        if(raw==null)return [];
        if(raw is not string value)throw new InvalidDataException("本季来源顺序类型不正确，请核对资料库。");
        try{
            if(JsonSerializer.Deserialize<string[]>(value) is {Length: >0 and <=160} ids)return ids;
        }catch(JsonException){}
        throw new InvalidDataException("本季来源顺序损坏，已暂停选源。请核对资料库。");
    }
    public string RoutePolicy(string show,int season)=>LocalOrder(show,season).Length==0?"全局顺序":"本季顺序";
    public SourceProvider[] SeasonProviders(string show,int season)=>OrderedProviders(show,season,SourceProviders(),true);
    // Only the UI needs a projected season rank. A request or observation
    // must retain the exact provider record from the global snapshot.
    SourceProvider[] OrderedProviders(string show,int season,SourceProvider[] all,bool displayRank=false){
        var ids=LocalOrder(show,season);
        if(ids.Length==0)return all;
        // New sources never silently displace the user's approved priorities.
        var lookup=all.ToDictionary(x=>x.Id);
        var selected=new List<SourceProvider>();
        foreach(var id in ids){
            if(string.IsNullOrEmpty(id)||!lookup.Remove(id,out var next))
                throw new InvalidDataException("本季顺序含缺失或重复的来源，请核对资料库。");
            selected.Add(next);
        }
        selected.AddRange(all.Where(x=>lookup.ContainsKey(x.Id)));
        return displayRank?selected.Select((p,i)=>p with{Rank=i+1}).ToArray():selected.ToArray();
    }
    public RouteReview ReadRouteReview(string show,int season,CancellationToken token=default){
        RouteReview? value=null;
        ReadHome(()=>value=RouteSnapshot(show,season,token));
        return value!;
    }
    RouteReview RouteSnapshot(string show,int season,CancellationToken token,HashSet<int>? received=null){
        token.ThrowIfCancellationRequested();
        var item=ShelfShow(show,season);
        var now=DateTimeOffset.UtcNow;
        var desk=ProjectDesk(show,season,now);
        received?.UnionWith(desk.Rows.Where(r=>r.Received).Select(r=>r.Episode));
        var catalog=Discoveries(now).SingleOrDefault(x=>x.Id==show&&x.Season==season&&x.Bound);
        var pin=PinnedSource(show,season);
        var candidates=SourceCandidates(show,season).Where(x=>x.Bound).ToLookup(x=>x.Source);
        var edition=CurrentEdition(show,season);
        var raw=RawSourceOptions(show,season);
        var options=ApplyEdition(raw,edition);
        var rawByKey=raw.ToDictionary(x=>(x.Source,x.Episode));
        var rawEpisodes=raw.Select(x=>x.Episode).ToHashSet();
        var paused=FeedPauses().Select(x=>x.Source).ToHashSet();
        var history=HealthSnapshot().Rows.Where(x=>x.Show==show&&x.Season==season).ToLookup(x=>x.Source);
        var bySource=options.ToLookup(x=>x.Source);
        var byEpisode=options.ToLookup(x=>x.Episode);
        var sources=SeasonProviders(show,season).Select((source,i)=>{
            var id=source.Id;
            bool held=paused.Contains(id),fixedHere=pin==id;
            var bound=candidates[id].FirstOrDefault();
            var health=history[id].MaxBy(x=>x.Id)?.Result??"未检查";
            var state=!source.Enabled?"停用":held?"来源暂停":!item.Tracking?"未开启追踪":
                pin!=""&&!fixedHere?"已固定其他来源":bound==null?"未关联作品":
                bound.Verdict is not ("精确" or "待确认")?"标题或季度待核对":
                bySource[id].Any()?"可选":raw.Any(x=>x.Source==id)?"版本已排除":health=="待复核"?"检查失败，待复核":"暂无可用分集";
            return new RouteSource(id,source.Name,source.Family,i+1,source.Enabled,fixedHere,held,bound!=null,
                bySource[id].Count(),bySource[id].Count(x=>x.Attachment),state,health);
        }).ToArray();
        var first=sources.FirstOrDefault(s=>s.Enabled&&s.Bound);
        // These are display hints only: a pin, pause or disabled source can hide
        // every route without erasing previously mapped episode numbers.
        var known=new HashSet<int>();
        using(var pages=Cmd("SELECT episodes FROM source_page WHERE show=$0 AND season=$1 AND chosen<>''",show,season))
        using(var r=pages.ExecuteReader()){
            while(r.Read()){
                token.ThrowIfCancellationRequested();
                foreach(int n in JsonSerializer.Deserialize<int[]>(r.GetString(0))??[])
                    if(n is >=1 and <=99999)known.Add(n);
            }
        }
        known.ExceptWith(desk.Rows.Select(r=>r.Episode));
        var rows=desk.Rows.Select(row=>{
            token.ThrowIfCancellationRequested();
            var r=row.Route;
            bool fallback=pin==""&&r!=null&&first!=null&&first.Id!=r.Source;
            var attachment=byEpisode[row.Episode].FirstOrDefault(x=>x.Attachment);
            var reason=r==null?(!item.Tracking?"未开启追踪":pin!=""?"固定来源不可用，不自动切换":"没有可用分集"):
                pin!=""?"固定来源":fallback?"靠前来源无可用分集，按序回落":"首选来源";
            if(r==null&&rawEpisodes.Contains(row.Episode))
                reason=pin!=""?"固定来源版本已排除，不自动切换":"版本已排除，请核对字幕与版本";
            if(r!=null&&edition.Active){
                var mark=Mark(rawByKey[(r.Source,r.Episode)]);
                reason=pin!=""?"固定来源":edition.Mode=="简中优先"?
                    (EditionRule.HasHans(mark)?"含简中优先":"无简中标记，按序回落"):fallback?"按序回落":"首选来源";
                reason+=" · "+mark.Reason;
            }
            if(attachment!=null&&attachment.Source!=r?.Source)reason+=" · 附件另有来源";
            return new RouteEpisode(row.Episode,r?.Source??"",row.Provider,row.Line,attachment?.Provider??"—",
                row.Provider,row.Gap,row.Origin,false,fallback,row.Review||r==null,row.CanReceive,row.CanMirror,reason,row.Next);
        }).Concat(known.Select(n=>new RouteEpisode(n,"","—","—","—","—","未核实","—",false,false,true,false,false,
            !item.Tracking?"未开启追踪":pin!=""?"固定来源不可用，不自动切换":"关联分集当前不可用","核对来源和独立目录")))
            .OrderBy(x=>x.Episode).ToArray();
        using var q=Cmd("SELECT coalesce(max(id),0) FROM events");
        var stamp=SweepHash(new{database=Path.GetFullPath(db.DataSource),desk.Revision,epoch=q.ExecuteScalar(),
            order=LocalOrder(show,season),options,sources,rows,catalog});
        return new(show,season,desk.Title,desk.Intent,desk.Generation,RoutePolicy(show,season),pin,desk.Status,
            catalog?.LastGood,catalog?.LastGood?.AddMinutes(45),item.Tracking,item.Download,item.Upload,sources,rows,stamp){
                EditionLabel=(edition.Mode=="不限"?"字幕不限":edition.Mode)+(edition.Exclude?" · 排除非正片":"")
            };
    }
    RouteReview FreshRoute(RouteReview report,CancellationToken token){
        var live=RouteSnapshot(report.Show,report.Season,token);
        if(SweepHash(live)!=SweepHash(report))throw new InvalidOperationException("分集来源或工作状态已变化，请刷新重选。");
        return live;
    }
    public RouteChoice[] ExplainRoute(RouteReview report,int episode,CancellationToken token=default){
        RouteChoice[] choices=[];
        ReadHome(()=>choices=ReadRouteChoices(FreshRoute(report,token),episode,token));
        return choices;
    }
    RouteChoice[] ReadRouteChoices(RouteReview live,int episode,CancellationToken token,EpisodeSourceProbe? probe=null){
        var row=live.Rows.SingleOrDefault(x=>x.Episode==episode)??throw new ArgumentException("请选择已有分集。");
        var raw=RawSourceOptions(live.Show,live.Season,probe).Where(x=>x.Episode==episode).ToArray();
        var edition=CurrentEdition(live.Show,live.Season);
        var options=ApplyEdition(raw,edition);
        var mirror=options.FirstOrDefault(x=>x.Attachment);
        return live.Sources.Select(s=>{
            token.ThrowIfCancellationRequested();
            var hit=options.FirstOrDefault(x=>x.Source==s.Id);
            bool winner=s.Id==row.Source;
            if(hit==null&&raw.FirstOrDefault(x=>x.Source==s.Id) is {} filtered)
                return new RouteChoice(s.Position,s.Id,s.Name,filtered.Line,"不可接收",
                    "版本已排除 · "+Mark(filtered).Reason,false,false);
            return new RouteChoice(s.Position,s.Id,s.Name,hit?.Line is {Length:>0}?hit.Line+" · "+hit.OriginalLabel:"—",
                hit?.Attachment==true?"已见附件 · 仍需本机授权":hit!=null?"仅观察":"—",
                winner?row.Reason:hit!=null?(edition.Active?"备选 · "+Mark(raw.First(x=>x.Source==s.Id)).Reason:"备选"):s.State=="可选"?"本集缺失或不可用":s.State,winner,mirror?.Source==s.Id);
        }).ToArray();
    }
    void WriteRoute(string show,int season,string[] ids,string pin){
        if(ids.Length>0){
            Exec("CREATE TABLE IF NOT EXISTS route_order(show TEXT,season INTEGER,providers TEXT NOT NULL,PRIMARY KEY(show,season))");
            Exec("INSERT OR REPLACE INTO route_order VALUES($0,$1,$2)",show,season,JsonSerializer.Serialize(ids));
        }else if(MigrationTable("route_order"))Exec("DELETE FROM route_order WHERE show=$0 AND season=$1",show,season);
        Exec("INSERT OR REPLACE INTO source_pin VALUES($0,$1,$2)",show,season,pin);
    }
    RoutePlan PlanRoutes(RouteReview report,string[] order,string pin,CancellationToken token){
        token.ThrowIfCancellationRequested();
        ShelfStopped();
        var prior=FreshRoute(report,token);
        var ids=order.ToArray();
        if(ids.Length!=0&&(ids.Length!=prior.Sources.Length||!ids.ToHashSet().SetEquals(prior.Sources.Select(x=>x.Id))))
            throw new ArgumentException("请完整排列全部来源，不能遗漏或重复。");
        if(pin!=""&&!prior.Sources.Any(x=>x.Id==pin&&x.Enabled))throw new InvalidOperationException("固定的来源不存在或已停用。");
        // Exercise exactly the same resolvers as the monitor, desk and batch receiver.
        // The savepoint includes lazy schema creation; preview never commits a setting.
        RouteReview? after=null;
        ReadHome(()=>{
            WriteRoute(prior.Show,prior.Season,ids,pin);
            after=RouteSnapshot(prior.Show,prior.Season,token);
        });
        var old=prior.Rows.ToDictionary(x=>x.Episode);
        var next=after!.Rows.ToDictionary(x=>x.Episode);
        var delta=old.Keys.Union(next.Keys).Order().Select(n=>{
            var before=old.GetValueOrDefault(n);
            if(!next.TryGetValue(n,out var row))
                return before! with{Source="",Provider="—",Line="—",Attachment="—",Changed=true,Alternative=false,
                    CanReceive=false,CanMirror=false,Review=true,Reason="调整后没有来源",Next="核对来源或恢复顺序"};
            return row with{Before=before?.Provider??"—",Changed=before==null||before.Source!=row.Source||
                before.Attachment!=row.Attachment||before.Line!=row.Line};
        }).ToArray();
        var stamp=SweepHash(new{prior,after,delta,ids,pin});
        return new(prior,after with{Rows=delta,Stamp="preview:"+stamp},ids,pin,stamp);
    }
    public RoutePlan PreviewRouteOrder(RouteReview report,string[] order,string pin,CancellationToken token=default){
        RoutePlan? result=null;
        ReadHome(()=>result=PlanRoutes(report,order,pin,token));
        return result!;
    }
    public void ApplyRouteOrder(RoutePlan plan,CancellationToken token=default)=>Atomic(()=>{
        var safe=PlanRoutes(plan.Previous,plan.Order,plan.Pin,token);
        if(SweepHash(plan)!=SweepHash(safe))throw new InvalidOperationException("选源预览已变化，请重新核对。");
        var old=safe.Previous;
        if(old.Pin==safe.Pin&&old.Policy==safe.Proposed.Policy&&
            old.Sources.Select(x=>x.Id).SequenceEqual(safe.Proposed.Sources.Select(x=>x.Id)))
            throw new InvalidOperationException("来源顺序和固定来源没有变化。");
        WriteRoute(old.Show,old.Season,safe.Order,safe.Pin);
        Event("ROUTE_ORDER",$"{old.Show} S{old.Season} · {safe.Proposed.Policy} · {(safe.Pin==""?"自动":safe.Pin)} · 变化 {safe.Proposed.Rows.Count(x=>x.Changed)} 集");
        token.ThrowIfCancellationRequested();
        return true;
    });
}
