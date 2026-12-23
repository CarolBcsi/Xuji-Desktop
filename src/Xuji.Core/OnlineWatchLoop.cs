namespace Xuji.Core;

public sealed record OnlineWatchStatus(string Show,int Subject,int Season,DateTimeOffset Due,string Status,int Failures);

// Explicit, cancellable desktop operation. Do not launch the Worker, change its control
// intent, install a scheduled task or infer permission to obtain any media.
public static class OnlineWatchLoop {
    public static Task RunAsync(string database,IProgress<string>? progress,CancellationToken token,bool integrated=false)=>
        Task.Run(async ()=>{
            token.ThrowIfCancellationRequested();
            string path=Path.GetFullPath(database);
            if(!File.Exists(path))throw new InvalidOperationException("请先建立番库。");
            string file=path+".public-watch.lock";
            MediaEngine.RejectLinks(file);
            FileStream claim;
            try{claim=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException ex){throw new IOException("自动查集正在运行或无法独占工作目录。",ex);}
            // Ownership lives on the file handle, not its contents, so process death
            // releases it. Never remove an old marker or open two schedulers.
            using(claim)
            using(var store=new Store(path)){
                await store.WatchPublicUpdates(progress,token,integrated).ConfigureAwait(false);
            }
        },token);
}

public sealed partial class Store {
    void InitOnlineWatch()=>Exec("""
        CREATE TABLE IF NOT EXISTS online_watch(
          show TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,
          due INTEGER NOT NULL,status TEXT NOT NULL,failures INTEGER NOT NULL,
          PRIMARY KEY(show,subject,season));
        CREATE TABLE IF NOT EXISTS online_watch_hold(host TEXT PRIMARY KEY,since INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS online_watch_day(id INTEGER PRIMARY KEY,day INTEGER NOT NULL);
        """);
    public OnlineWatchStatus[] WatchStatuses(){
        InitOnlineWatch();
        using var cmd=Cmd("SELECT show,subject,season,due,status,failures FROM online_watch ORDER BY due,show");
        using var rows=cmd.ExecuteReader();
        var result=new List<OnlineWatchStatus>();
        while(rows.Read())result.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2),
            DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(3)),rows.GetString(4),rows.GetInt32(5)));
        return result.ToArray();
    }
    public string[] OnlineWatchHolds(){
        InitOnlineWatch();
        using var cmd=Cmd("SELECT host FROM online_watch_hold ORDER BY host");
        using var rows=cmd.ExecuteReader();
        var result=new List<string>();
        while(rows.Read())result.Add(rows.GetString(0));
        return result.ToArray();
    }
    public void ReviewOnlineWatchHold(string host)=>Atomic(()=>{
        ShelfStopped();
        InitOnlineWatch();
        using var cmd=Cmd("DELETE FROM online_watch_hold WHERE host=$0 AND since<=$1",
            host,DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds());
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("没有此暂停记录，或尚未满一小时。");
        Event("ONLINE_WATCH_REVIEW",host);
        return true;
    });
    void PauseWatchHost(string host){
        InitOnlineWatch();
        Exec("INSERT OR IGNORE INTO online_watch_hold(host,since) VALUES($0,$1)",host,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }
    // The catalogue and the player are two entry points into the same service.
    // Preserve the original host in the review UI. One hold covers both.
    internal static bool WatchHostPaused(IEnumerable<string> holds,string host){
        static string Service(string value)=>value.ToLowerInvariant() switch{
            "api.xifanacg.com" or "next.xifanacg.com"=>"next.xifanacg.com",
            var name=>name
        };
        var key=Service(host);
        return holds.Any(item=>Service(item)==key);
    }
    internal bool WatchProviderPaused(SourceProvider provider)=>provider.Id=="AniCh"?WatchHostPaused(OnlineWatchHolds(),AniChWatchHost):
        LookupAddress(provider,"") is {} site&&WatchHostPaused(OnlineWatchHolds(),site.IdnHost);
    string WatchWaiting(string fallback){
        var holds=OnlineWatchHolds();
        if(holds.Length==0)return fallback;
        var active=SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)).ToArray();
        if(active.Length==0||!active.All(p=>PrimaryDownloadProvider(p)||p.Id=="AniCh"))return fallback;
        var held=active.Where(WatchProviderPaused)
            .Select(p=>p.Id=="FSDM"?"番薯":p.Id=="AniCh"?"AniCh":"稀饭").ToArray();
        if(held.Length==0)return fallback;
        return held.Length==active.Length?string.Join("、",held)+" 暂停待复核，保留待下载集，不使用其他来源。":
            fallback+" "+string.Join("、",held)+" 暂停待复核。";
    }
    // Search and detail share the same transport policy as their interactive versions.
    // Gate each HTTP request, not just the first one for each show.
    sealed class WatchHandler(Store store,Action guard,HttpMessageHandler? transport=null):DelegatingHandler(transport??PublicCatalogTransport()){
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            var host=request.RequestUri!.IdnHost;
            if(WatchHostPaused(store.OnlineWatchHolds(),host))throw new InvalidDataException("自动追踪待复核");
            if(InnerHandler is CatalogTransport catalog)catalog.Policy.Check(request.RequestUri);
            await Task.Delay(TimeSpan.FromSeconds(2),ct).ConfigureAwait(false);
            guard();
            if(WatchHostPaused(store.OnlineWatchHolds(),host))throw new InvalidDataException("自动追踪待复核");
            if(store.FeedPauses().Any(x=>x.Host.Equals(host,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("站点已暂停");
            HttpResponseMessage response;
            try{response=await base.SendAsync(request,ct).ConfigureAwait(false);}
            catch(HttpRequestException e)when(e.StatusCode is {} code&&(int)code is 401 or 403 or 407 or 412 or 429 or 451 or 456){
                store.PauseWatchHost(host);
                throw new InvalidDataException("站点拒绝，自动追踪待复核");
            }
            catch(Exception e)when(e is HttpRequestException or IOException or TimeoutException or OperationCanceledException){
                store.WatchConnectionIssue(host,e);
                throw;
            }
            if((int)response.StatusCode is 401 or 403 or 407 or 412 or 429 or 451 or 456||
               !response.IsSuccessStatusCode&&response.Headers.RetryAfter!=null){
                response.Dispose();
                store.PauseWatchHost(host);
                throw new InvalidDataException("站点拒绝，自动追踪待复核");
            }
            if((int)response.StatusCode is 502 or 503 or 504 or 522)
                store.watchOutcome?.Interrupted(host,$"HTTP {(int)response.StatusCode}");
            return response;
        }
    }
    bool WatchAllowed(ShowRow row,int subject,int season)=>
        row.Tracking&&!IsShowRemoved(row.Id)&&!IsReviewBlocked(row.Id,season)&&
        BangumiFor(row.Id)==subject&&
        !Pauses().Any(p=>p.Paused&&(p.Scope=="preparation"||p.Scope=="show"&&p.Key==row.Id));

    // The legacy Season field is an upload collection ID, not an ordinal.
    int WatchSeason(ShowRow row,BangumiEntry entry){
        var parts=new[]{row.Site,row.Local,entry.Chinese,entry.Name}.Where(s=>!string.IsNullOrWhiteSpace(s))
            .Select(SourceMatching.Parse).ToArray();
        if(parts.Any(p=>p.Invalid||p.Year!=0&&entry.Year!=0&&entry.Year!=p.Year))return 0;
        if(parts.Where(p=>p.Part>0).Select(p=>p.Part).Distinct().Count()>1)return 0;
        var seasons=parts.Where(x=>x.Season>0).Select(x=>x.Season).ToHashSet();
        using var q=Cmd("""
            SELECT season FROM source_page WHERE show=$0 AND chosen!=''
            UNION SELECT season FROM source_pin WHERE show=$0 AND provider!=''
            """,row.Id);
        using var r=q.ExecuteReader();
        while(r.Read())seasons.Add(r.GetInt32(0));
        return seasons.Count switch{0=>1,1 when seasons.First() is >=1 and <=9999=>seasons.First(),_=>0};
    }
    void WatchSave(OnlineWatchStatus row)=>Exec(
        "INSERT OR REPLACE INTO online_watch(show,subject,season,due,status,failures) VALUES($0,$1,$2,$3,$4,$5)",
        row.Show,row.Subject,row.Season,row.Due.ToUnixTimeSeconds(),row.Status,row.Failures);

    async Task UpdateWatchDay((string Intent,long Generation) control,IProgress<string>? progress,CancellationToken token,WatchNetworkRecovery network){
        const string host="api.bgm.tv";
        if(OnlineWatchHolds().Contains(host)||FeedPauses().Any(x=>x.Host==host)||
           Pauses().Any(p=>p.Paused&&p.Scope=="preparation"))return;
        int day=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime).DayNumber;
        using(var read=Cmd("SELECT day FROM online_watch_day WHERE id=1"))
            if(read.ExecuteScalar() is long last&&last>=day&&(last>day||!network.CalendarReady(day,DateTimeOffset.UtcNow)))return;
        if(!Shows().Any(s=>s.Tracking&&!IsOfflineSample(s)&&BangumiFor(s.Id) is >0&&!IsShowRemoved(s.Id)&&!IsReviewBlocked(s.Id)))return;
        token.ThrowIfCancellationRequested();
        if(Control()!=control)return;
        // Reserve today's public update before the request, including failed attempts.
        Exec("INSERT OR REPLACE INTO online_watch_day VALUES(1,$0)",day);
        network.ReserveCalendar(day);
        progress?.Report("正在同步 Bangumi 公开日历及原有名单…");
        try{
            var entries=await BangumiOnline.FetchAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(Control()!=control||Pauses().Any(p=>p.Paused&&p.Scope=="preparation"))return;
            SaveBangumiCalendar(entries);
            token.ThrowIfCancellationRequested();
            if(Control()!=control)return;
            progress?.Report($"本期日历 {entries.Length} 部 · 只检查已绑定的追踪条目");
        }catch(Exception e)when(e is IOException or InvalidDataException or TimeoutException or InvalidOperationException){
            if(e.Message.Contains("请求频繁")||WatchDenied(e.Message))
                PauseWatchHost(host);
            else if(WatchNetworkRecovery.Temporary(e)&&network.RetryCalendar(DateTimeOffset.UtcNow)){
                progress?.Report(WatchNetworkRecovery.Prefix+"日历连接中断，保留原名单并稍后自动复查。");
                return;
            }
            Event("ONLINE_WATCH_CALENDAR","日历同步未完成，保留已有名单，当日不再自动请求。");
            progress?.Report("日历同步未完成，按已关联名单继续。");
        }
    }

    HashSet<string> DelegatedWatchSources(string show,int season,SourceCandidate[] bound){
        var subscriptions=AutoFeeds(show).Where(f=>f.Season==season&&f.Url!="").ToArray();
        return bound.Where(h=>subscriptions.Any(f=>f.Source==h.Source&&f.Binding==AutoBinding(h)))
            .Select(h=>h.Source).ToHashSet();
    }

    internal async Task WatchPublicUpdates(IProgress<string>? progress,CancellationToken token,bool integrated=false){
        var control=Control();
        bool preparing=control.Intent=="simulation"&&Dispatch().Mode==WorkMode.Prepare;
        if(!preparing)ShelfStopped();
        InitOnlineWatch();InitShelf();
        var network=new WatchNetworkRecovery();
        while(true){
            token.ThrowIfCancellationRequested();
            if(Control()!=control){progress?.Report("主队列代次变化，自动查集已停止。");return;}
            var connection=WatchNetworkState.Read();
            var change=network.Observe(connection,Environment.TickCount64);
            var resumed=change is WatchNetworkChange.Restored or WatchNetworkChange.Direct;
            if(change!=WatchNetworkChange.None)
                progress?.Report(WatchNetworkRecovery.Prefix+WatchNetworkRecovery.Describe(connection,change));
            if(network.Waiting){
                await Task.Delay(TimeSpan.FromSeconds(6),token).ConfigureAwait(false);
                continue;
            }
            if(resumed)network.WakeCalendar(DateTimeOffset.UtcNow);
            await UpdateWatchDay(control,progress,token,network).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(Control()!=control)return;
            var calendar=BangumiEntries().ToDictionary(x=>x.Id);
            var prior=WatchStatuses().ToDictionary(x=>(x.Show,x.Subject,x.Season));
            var list=new List<(ShowRow Row,OnlineWatchStatus State)>();
            var now=DateTimeOffset.UtcNow;
            int woken=0;
            foreach(var show in Shows().Where(x=>x.Tracking&&!IsOfflineSample(x))){
                token.ThrowIfCancellationRequested();
                var id=BangumiFor(show.Id)??0;
                if(id<=0||!calendar.ContainsKey(id))continue;
                int ordinal=Ordinal(show,calendar.GetValueOrDefault(id));
                if(!WatchAllowed(show,id,ordinal))continue;
                var state=prior.GetValueOrDefault((show.Id,id,ordinal))??new(show.Id,id,ordinal,DateTimeOffset.UnixEpoch,"等待",0);
                if(ordinal==0){
                    if(state.Due<=now)WatchSave(state with{Due=now.AddHours(12),Status="季号或年份冲突，未联网"});
                    continue;
                }
                if(resumed&&WatchNetworkRecovery.Recoverable(state,now)){
                    state=state with{Due=now};
                    WatchSave(state);
                    woken++;
                }
                list.Add((show,state));
            }
            if(resumed){
                string note="";
                if(change==WatchNetworkChange.Direct&&integrated&&preparing){
                    var target=list.FirstOrDefault(x=>CanCheckFsdm(x.Row,x.State));
                    if(target.Row!=null)note=await CheckFsdmAfterSwitch(target.Row,target.State,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(Control()!=control)return;
                }
                progress?.Report(WatchNetworkRecovery.Prefix+WatchNetworkRecovery.Describe(connection,change)+
                    $"提前复查 {woken} 部因网络中断的番剧。"+note);
            }
            var repairs=CurrentPublicIndex()?.Repairs.Values.Where(r=>r.Ready).Select(r=>r.ShowId).ToHashSet();
            var next=list.OrderByDescending(x=>x.State.Due<=now&&repairs?.Contains(x.Row.Id)==true)
                .ThenBy(x=>x.State.Due).ThenBy(x=>x.Row.Id,StringComparer.Ordinal).FirstOrDefault();
            if(next.State==null||next.State.Due>now){
                var holds=OnlineWatchHolds();
                var wait=next.State==null?"暂无可追踪的已关联番剧，请核对开关、季度或暂停项。":
                    $"已追踪 {list.Count} 部 · 下次 {next.State.Due.ToLocalTime():MM-dd HH:mm}";
                progress?.Report(wait+(holds.Length==0?"":" · 待复核："+string.Join("、",holds)));
                await Task.Delay(TimeSpan.FromSeconds(20),token).ConfigureAwait(false);
                continue;
            }
            var current=next.State;
            var row=next.Row;
            int season=current.Season;
            string showId=current.Show;
            var epoch=SourcePolicyEpoch();
            void Guard(){
                token.ThrowIfCancellationRequested();
                if(Control()!=control||SourcePolicyEpoch()!=epoch||(BangumiFor(showId)??0)!=current.Subject||
                   current.Subject>0&&!WatchAllowed(row,current.Subject,season)||IsReviewBlocked(showId,season)||
                   ShelfShow(showId,season)!=row||Ordinal(row,calendar.GetValueOrDefault(current.Subject))!=season)
                    throw new InvalidOperationException("追踪配置变化。");
            }
            // Persist a cooldown *before* issuing traffic. A crash must not produce
            // an immediate automatic retry when this operation is next enabled.
            WatchSave(current with{Due=now.AddMinutes(10),Status="查询中或上次中断，限频等待"});
            var summary="";
            bool successful=false;
            var resultNote=watchOutcome=new WatchOutcome();
            try{
                Guard();
                // Only the integrated action may add a unique exact match in preparation.
                // Never replace an existing binding, feed or source order here.
                var bound=SourceCandidates(showId,season).Where(h=>h.Bound&&h.Verdict=="精确").ToArray();
                var air=await LoadAir(showId,current.Subject,token).ConfigureAwait(false);
                Guard();
                AniChWatchWork? accountCatalog=null;
                if(integrated&&preparing&&row.Download){
                    await BindWatchSources(showId,season,Guard,progress,token,accountCatalog:work=>accountCatalog=work).ConfigureAwait(false);
                    Guard();
                    var pin=PinnedSource(showId,season);
                    var eligible=SeasonProviders(showId,season).Where(p=>p.Enabled&&p.DownloadAllowed&&
                        (pin==""||p.Id==pin)&&!WatchProviderPaused(p)).Select(p=>p.Id).ToHashSet();
                    bound=SourceCandidates(showId,season).Where(h=>h.Bound&&h.Verdict=="精确"&&eligible.Contains(h.Source)).ToArray();
                    if(bound.Length==0){
                        SaveProof(row,season,current.Subject,air,[]);
                        throw new InvalidOperationException("当前没有可用的精确匹配");
                    }
                }
                if(preparing&&bound.Length==0){
                    // Diagnostic searches never bind an unmapped work or change a running queue.
                    var probe=await InspectSourcesCore(showId,season,()=>new WatchHandler(this,Guard),null,token,air).ConfigureAwait(false);
                    Guard();
                    foreach(var c in probe.Where(c=>c.NeedsVerification)){
                        var p=SourceProviders().FirstOrDefault(x=>x.Name==c.Provider);
                        if(p!=null&&LookupAddress(p,"") is {} u)PauseWatchHost(u.IdnHost);
                    }
                    SaveProof(row,season,current.Subject,air,probe);
                    successful=probe.Any(x=>x.Episodes>0);
                    summary=$"仅观察 · {probe.Count(x=>x.Episodes>0)} 源读到分集 · 待核对来源";
                }else{
                bool boundOnly=preparing;
                HashSet<string> delegated=preparing?DelegatedWatchSources(showId,season,bound):[];
                var found=boundOnly
                    ?bound.Where(h=>!delegated.Contains(h.Source))
                        .Select(h=>new OnlineSourceResult(h.Source,h.Provider,1,"已绑定",h.Link)).ToArray()
                    :await SearchOnlineCoreAsync(showId,season,new WatchHandler(this,Guard),progress,token)
                        .ConfigureAwait(false);
                var observed=found.Select(x=>new SourceCheck(x.Name,x.Status,"未取得可核实分集。")).ToDictionary(x=>x.Provider);
                int matched=0,completed=0,added=0;
                foreach(var result in found){
                    Guard();
                    if(WatchDenied(result.Status)&&LookupAddress(Provider(result.Source),"") is {} uri)
                        PauseWatchHost(uri.IdnHost);
                    if(result.ExactLink==""){resultNote.Note(result.Name,result.Status);continue;}
                    if(!SupportsPublicEpisodes(result.Name)&&!(result.Source=="AniCh"&&accountCatalog!=null))continue;
                    matched++;
                    try{
                        var hit=boundOnly?bound.Single(x=>x.Source==result.Source):FollowExactResult(showId,season,result);
                        var report=result.Source=="AniCh"?SaveAniChCatalog(hit,accountCatalog!,air,Guard):
                            await RefreshOnlineEpisodesCoreAsync(hit,true,new WatchHandler(this,Guard),token,
                            preparing?control.Generation:null,air)
                            .ConfigureAwait(false);
                        if(report.Status=="ok"){
                            completed++;added+=report.Added;
                            var nums=report.Entries.Select(e=>e.Episode).Distinct().Order().ToArray();
                            var revision=CurrentPack(hit).Revision;
                            var mapping=PackLine(revision);
                            var line=mapping?.Line??"";
                            var lines=EpisodeLines(revision);
                            var simplified=hit.Source=="AniCh"?Array.Empty<int>():nums.GroupBy(n=>lines.GetValueOrDefault(n,line))
                                .Where(g=>WatchRank(PlaybackMark(hit,g.Key))==0).SelectMany(g=>g).Order().ToArray();
                            observed[result.Name]=new(result.Name,result.Status,report.Reason,nums.Length){
                                Numbers=nums,Selected=nums,Line=line,Lines=lines,Shift=mapping?.Shift??0,ExactTitle=hit.Title,
                                Work=hit.Provider=="girigiri愛動漫"&&int.TryParse(hit.Link,out int work)?work:0,
                                Simplified=simplified
                            };
                        }else resultNote.Note(result.Name,report.Reason,true);
                    }catch(InvalidDataException e){
                        resultNote.Note(result.Name,e,true);
                        if(e.Message==FsdmInterrupted)resultNote.Interrupted(FsdmHost,"传输中断");
                        else if(WatchDenied(e.Message)&&LookupAddress(Provider(result.Source),"") is {} site){
                            observed[result.Name]=new(result.Name,result.Status,e.Message);
                            PauseWatchHost(site.IdnHost);
                        }
                    }catch(Exception e)when(e is HttpRequestException or IOException or TimeoutException or InvalidOperationException){
                        resultNote.Note(result.Name,e,true);
                        if(LookupAddress(Provider(result.Source),"") is {} address)WatchConnectionIssue(address.IdnHost,e);
                    }
                }
                Guard();
                if(delegated.Count>0){
                    var verified=AutoFeeds(showId).Where(f=>f.Season==season&&f.Failures==0&&f.Revision!=""&&
                        f.Due>DateTimeOffset.UtcNow.UtcTicks&&delegated.Contains(f.Source)).ToArray();
                    foreach(var f in verified){
                        var hit=bound.Single(h=>h.Source==f.Source);
                        var pack=CurrentPack(hit);
                        if(f.Revision!=pack.Revision)continue;
                        var nums=pack.Episodes.Distinct().Order().ToArray();
                        observed[hit.Provider]=new(hit.Provider,"订阅已更新","按已核准频道回读。",nums.Length){Numbers=nums,Selected=nums};
                    }
                }
                SaveProof(row,season,current.Subject,air,observed.Values.ToArray());
                // A subscription is a separate operation; do not count it as a successful web read.
                var onlyFeeds=matched==0&&delegated.Count>0;
                successful=completed>0||onlyFeeds;
                summary=onlyFeeds?$"{delegated.Count} 源由订阅循环刷新，未查网页":
                    completed>0?$"读集 {completed}/{matched} 源 · 新观察 {added} 条":
                    matched==0?"无唯一精确分集来源，保留原记录":"分集读取未完成，保留原记录";
                if(!onlyFeeds&&delegated.Count>0)summary+=$" · {delegated.Count} 源由订阅刷新";
                }
            }catch(OperationCanceledException)when(token.IsCancellationRequested){
                WatchSave(current with{Due=DateTimeOffset.UtcNow.AddMinutes(2),Status="已取消，限频等待"});
                throw;
            }catch(Exception e)when(e is IOException or InvalidDataException or HttpRequestException or
                TimeoutException or InvalidOperationException or ArgumentException or OperationCanceledException){
                summary=e is InvalidDataException or InvalidOperationException?e.Message:"查询未完成，暂缓复查";
            }finally{watchOutcome=null;}
            if(Control()!=control)return;
            var failures=successful?0:Math.Min(7,current.Failures+1);
            var today=(int)DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DayOfWeek;
            var interval=successful?(calendar.GetValueOrDefault(current.Subject)?.Weekday==(today==0?7:today)?60:360):
                Math.Min(720,15*(1<<(failures-1)));
            var failuresByHost=resultNote.FailedHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(failuresByHost.Count>0){
                var holds=OnlineWatchHolds().Concat(FeedPauses().Select(x=>x.Host)).ToArray();
                bool calendarFailed=failuresByHost.Contains("api.bgm.tv");
                failuresByHost.RemoveWhere(h=>WatchHostPaused(holds,h));
                if(failuresByHost.Count>0){
                    if(!successful||calendarFailed){
                        failures=Math.Min(7,current.Failures+1);
                        interval=WatchNetworkRecovery.DelayMinutes(failures);
                    }
                }
            }
            summary=resultNote.Summary(summary,failuresByHost,h=>h==FsdmHost?"番薯":h);
            var due=DateTimeOffset.UtcNow.AddMinutes(interval);
            WatchSave(current with{Due=due,Status=summary,Failures=failures});
            progress?.Report($"{row.Site} S{season} · {summary} · 下次 {due.ToLocalTime():MM-dd HH:mm}");
            await Task.Delay(TimeSpan.FromSeconds(2),token).ConfigureAwait(false);
        }
    }
}
