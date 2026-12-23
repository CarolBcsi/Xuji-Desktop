namespace Xuji.Core;

public sealed partial class Store {
    // Transient, in memory only. The player may return a signed link.
    sealed record WatchOption(SourceRoute Route,string Line,PlayMedia? Media=null,double? Seconds=null,DurationVerdict? Verdict=null,AniChLine? AniCh=null);
    internal static string DurationOrigin(Uri media)=>media.GetLeftPart(UriPartial.Path);
    // Two player plug-ins share one subject catalogue and one playback origin.
    // Both remain selectable, but they must never outvote an independent site.
    internal static string DurationSite(SourceRoute route)=>UsesBangumiCatalog(route.Provider)?FlowId("次元城"):route.Source;
    PublicVodTarget WatchTarget(SourceRoute route,int subject){
        var hit=AutoBindingChoice(route.Show,route.Season,route.Source);
        if(!int.TryParse(hit.Link,out int work)||work<=0||route.Original<=0||
            OnlineWatchHolds().Any(x=>x is "akua.girigirilove.com" or "m3u8.girigirilove.com"))
            throw new InvalidOperationException("公开来源暂停或编号不符。");
        return new(route.Show,subject,work,hit.Title,route.Original,route.Episode,route.Line);
    }
    async Task<WatchOption[]> CompareWatchDurations(IReadOnlyList<SourceRoute> routes,
        Func<PlayPageRequest,CancellationToken,Task<PlayMedia>> resolve,CancellationToken ct,
        Func<HttpMessageHandler>? transport,Func<Uri,CancellationToken,Task<string>>? reader,IProgress<string>? progress,Action? localGuard=null){
        var first=routes[0];
        var prior=ReadWatch(first.Show,first.Season,first.Episode);
        if(prior!=null&&!await NeedsWatchUpgrade(prior,ct).ConfigureAwait(false))return [new(first,prior.Line)];
        var start=Control();
        var subject=BangumiFor(first.Show)??0;
        // WatchPlan has already checked the calendar, episode range and fresh
        // binding. Unknown captions can corroborate this exact episode only.
        var proof=Proof(first.Show);
        var checkedSites=routes.Select(r=>r.Source).ToHashSet();
        var peers=proof==null||proof.Subject!=subject||proof.Season!=first.Season||!ProofHasRoute(proof,first)
            ?Array.Empty<SourceRoute>()
            :SourceOptions(first.Show,first.Season).Where(r=>r.Episode==first.Episode&&!checkedSites.Contains(r.Source)&&
                SupportsPlayPage(r.Source)&&!r.Attachment&&ProofHasRoute(proof,r)&&WatchRouteAllowed(r,subject,true)&&
                !WatchHostPaused(OnlineWatchHolds(),WatchHost(r))).DistinctBy(r=>r.Source).ToArray();
        // Preserve ordinary failover for a lone source. There is no independent comparison here.
        if(checkedSites.Count+peers.Length<2&&first.Source!="AniCh"){
            progress?.Report($"{first.Title} 第 {first.Episode} 话 · 仅一个可用来源，无法跨站比时长。");
            return routes.Select(r=>new WatchOption(r,r.Line)).ToArray();
        }
        var choices=new List<WatchOption>();
        var samples=new List<DurationSample>();
        foreach(var route in routes.Concat(peers)){
            bool timingOnly=!checkedSites.Contains(route.Source);
            if((route.Show,route.Season,route.Episode)!=(first.Show,first.Season,first.Episode))
                throw new InvalidDataException("不能跨番季或集号比对时长。");
            void Guard(){
                ct.ThrowIfCancellationRequested();
                localGuard?.Invoke();
                if(Control()!=start||(localGuard==null?Dispatch().Mode!=WorkMode.Prepare:start.Intent!="stopped")||
                   !WatchRouteAllowed(route,subject,timingOnly))
                    throw new InvalidOperationException("名单、来源或运行状态已变化。");
            }
            Guard();
            var label=$"{route.Title} 第 {route.Episode} 话 · {route.Provider}"+(timingOnly?" · 仅比时长":"");
            var pages=new List<(string Line,Uri Page)>();
            try{
                if(route.Source=="AniCh"){
                    var matches=await AniChWatchLinesAsync(route,Guard,ct,transport,progress).ConfigureAwait(false);
                    foreach(var match in matches){
                        Guard();
                        if(match.Seconds is not double length||!EpisodeDurationConsensus.Valid(length))continue;
                        samples.Add(new(DurationSite(route),length,DurationOrigin(match.Media.Url)));
                        choices.Add(new(route,match.Line,match.Media,length,AniCh:match.Origin));
                    }
                    if(matches.Length==0)progress?.Report(label+" · 本集没有已核实的简中线路。");
                    continue;
                }
                if(route.Source==PublicIndexSource)
                    pages.Add((route.Line,await PublicVodIndex.ResolveAsync(WatchTarget(route,subject),ct).ConfigureAwait(false)));
                else await ResolveBoundPage(route,ct,reader,pages,timingOnly).ConfigureAwait(false);
            }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                if(WatchHold(e))PauseWatchHost(WatchHost(route));
                progress?.Report($"{label} · {WatchReason(e)}");continue;
            }
            foreach(var (line,page) in pages){
                Guard();
                if(!timingOnly&&!AutoLine(route.Source,PlaybackMark(route,line)))continue;
                if(PlaybackLineBlocklist.Listed(route.Source,line)||PlaybackLineBlocklist.Listed(page)||
                   WatchHostPaused(OnlineWatchHolds(),page.IdnHost))continue;
                try{
                    PlayMedia media=route.Source==PublicIndexSource?new(page,"GET"):
                        await resolve(new(route.Source,route.Show,route.Season,route.Episode,page),ct).ConfigureAwait(false);
                    PlaybackLineBlocklist.CheckCapture(page,media);
                    Guard();
                    var seconds=await MediaDurationProbe.GetAsync(media,ct,transport).ConfigureAwait(false);
                    Guard();
                    if(seconds is double measured)samples.Add(new(DurationSite(route),measured,DurationOrigin(media.Url)));
                    if(!timingOnly)choices.Add(new(route,line,media,seconds));
                    progress?.Report(label+" · "+line+(seconds is {} duration?$" · {duration:F2} 秒":" · 暂无可靠时长"));
                    if(timingOnly&&seconds.HasValue)break;
                }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                    progress?.Report($"{label} · {line} · {WatchReason(e)}");
                    if(WatchHold(e)){PauseWatchHost(WatchHost(route));break;}
                }
            }
        }
        var verdict=EpisodeDurationConsensus.Evaluate(samples);
        string summary=$"{first.Title} S{first.Season} E{first.Episode} · "+verdict.Message;
        progress?.Report(summary);
        Event("WATCH_DURATION",summary);
        if(verdict.Disputed)return [];
        var accepted=new List<WatchOption>();
        foreach(var option in choices){
            if(option.Seconds is {} seconds&&verdict.Outlier(seconds)){
                var reason=$"{option.Route.Provider} · {option.Line} · {seconds:F2} 秒偏离多数，跳过本集。";
                progress?.Report(reason);
                Event("WATCH_DURATION_SKIP",summary+" "+reason);
                continue;
            }
            if(WatchHostPaused(OnlineWatchHolds(),WatchHost(option.Route)))continue;
            accepted.Add(option with{Verdict=verdict});
        }
        // Stable sorting preserves the user's provider order within each caption tier.
        return accepted.OrderBy(x=>WatchRank(PlaybackMark(x.Route,x.Line)))
            .ThenBy(x=>x.Route.Source=="AniCh"?1:0)
            .ThenBy(x=>x.Seconds.HasValue?0:1)
            .ThenBy(x=>prior!=null&&x.Route.Source==prior.Route.Source&&x.Line==prior.Line?1:0).ToArray();
    }
}
