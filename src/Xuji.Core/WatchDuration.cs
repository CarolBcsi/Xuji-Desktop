namespace Xuji.Core;

public sealed partial class Store {
    // Transient, in memory only. The player may return a signed link.
    sealed record WatchOption(SourceRoute Route,string Line,PlayMedia? Media=null,double? Seconds=null,DurationVerdict? Verdict=null,AniChLine? AniCh=null){
        internal (string File,string Digest)? StagedTraditional{get;init;}
    }
    // A label is only a hint. If a purported simplified or unlabelled line
    // proves traditional, keep its verified bytes ahead of untried traditional
    // lines, but let the other possible simplified candidates finish first.
    internal sealed class WatchCaptionPlan<T> {
        readonly Queue<T> pending=new(),verified=new(),traditional=new();
        readonly Dictionary<string,int> probes=new();
        internal WatchCaptionPlan(IEnumerable<T> options,Func<T,EditionMark> caption){
            var unlabelled=new List<T>();
            foreach(var option in options){
                var mark=caption(option);
                if(mark.Extra)continue;
                if(mark.Language=="繁中")traditional.Enqueue(option);
                else if(EditionRule.HasHans(mark))pending.Enqueue(option);
                else if(mark.Language=="未知")unlabelled.Add(option);
            }
            foreach(var option in unlabelled)pending.Enqueue(option);
        }
        internal IEnumerable<T> Choices(){
            while(pending.TryDequeue(out var candidate))yield return candidate;
            while(verified.TryDequeue(out var fallback))yield return fallback;
            while(traditional.TryDequeue(out var last))yield return last;
        }
        internal bool Defer(T option,bool moreLines){
            if(!moreLines&&pending.Count==0&&verified.Count==0)return false;
            verified.Enqueue(option);
            return true;
        }
        internal bool TryProbe(string provider){
            int used=probes.GetValueOrDefault(provider);
            if(used>=2)return false;
            probes[provider]=used+1;
            return true;
        }
        internal void Missing(string provider)=>probes[provider]=Math.Max(0,probes.GetValueOrDefault(provider)-1);
    }
    WatchCaptionPlan<WatchOption> CaptionPlan(WatchOption[] options)=>
        new(options,x=>PlaybackMark(x.Route,x.Line));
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
        string aniChNote="";
        foreach(var route in routes.Concat(peers)){
            bool timingOnly=!checkedSites.Contains(route.Source);
            if((route.Show,route.Season,route.Episode)!=(first.Show,first.Season,first.Episode))
                throw new InvalidDataException("不能跨番季或集号比对时长。");
            if(WatchHostPaused(OnlineWatchHolds(),WatchHost(route))||PlaybackLineBlocklist.Listed(route.Source,route.Line))continue;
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
                    var audit=new AniChCandidateAudit();
                    var matches=await AniChWatchLinesAsync(route,Guard,ct,transport,progress,audit).ConfigureAwait(false);
                    foreach(var match in matches){
                        Guard();
                        if(match.Seconds is not double length||!EpisodeDurationConsensus.Valid(length))continue;
                        try{CheckWatchAddress(route,subject,match.Origin.StableAdLine,match.Media,ct);}
                        catch(EpisodeConflict error){progress?.Report(label+" · "+error.Message);continue;}
                        samples.Add(new(DurationSite(route),length,DurationOrigin(match.Media.Url)));
                        if(!timingOnly)choices.Add(new(route,match.Line,match.Media,length,AniCh:match.Origin));
                    }
                    if(matches.Length==0||audit.Cooling>0)aniChNote=audit.Summary();
                    continue;
                }
                if(route.Source==PublicIndexSource)
                    pages.Add((route.Line,await PublicVodIndex.ResolveAsync(WatchTarget(route,subject),ct).ConfigureAwait(false)));
                else await ResolveBoundPage(route,ct,reader,pages,timingOnly).ConfigureAwait(false);
            }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                if(WatchHold(e))PauseWatchHost(WatchHost(route),e);
                if(route.Source=="AniCh")aniChNote="AniCh "+(WatchNetworkRecovery.Temporary(e)?
                    WatchOutcome.Transport(e):WatchOutcome.Classify(e.Message,true));
                progress?.Report($"{label} · {WatchReason(e)}");continue;
            }
            foreach(var (line,page) in pages){
                Guard();
                if(!timingOnly&&!EligibleWatchCaption(route,line))continue;
                if(PlaybackLineBlocklist.Listed(route.Source,line)||PlaybackLineBlocklist.Listed(page)||
                   WatchHostPaused(OnlineWatchHolds(),page.IdnHost))continue;
                try{
                    PlayMedia media=route.Source==PublicIndexSource?new(page,"GET"):
                        await resolve(new(route.Source,route.Show,route.Season,route.Episode,page),ct).ConfigureAwait(false);
                    PlaybackLineBlocklist.CheckCapture(page,media);
                    Guard();
                    if(WatchMediaHeld(media))continue;
                    if(WatchMediaCoolingReason(route,line,media,DateTimeOffset.UtcNow) is {} reason){
                        progress?.Report(label+" · "+line+" · "+reason+"，继续其他地址");
                        continue;
                    }
                    CheckWatchAddress(route,subject,line,media,ct);
                    MediaDurationProbe.Failure? failure=null;
                    var seconds=await MediaDurationProbe.ReadAsync(media,ct,transport,x=>failure=x).ConfigureAwait(false);
                    Guard();
                    if(failure==MediaDurationProbe.Failure.NotFound){
                        RememberMissingMedia(route,line,media,DateTimeOffset.UtcNow);
                        progress?.Report(label+" · "+line+" · HTTP 404，跳过该地址");
                        continue;
                    }
                    if(seconds is double measured)samples.Add(new(DurationSite(route),measured,DurationOrigin(media.Url)));
                    if(!timingOnly)choices.Add(new(route,line,media,seconds));
                    progress?.Report(label+" · "+line+(seconds is {} duration?$" · {duration:F2} 秒":" · 暂无可靠时长"));
                    if(timingOnly&&seconds.HasValue)break;
                }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                    progress?.Report($"{label} · {line} · {WatchReason(e)}");
                    if(WatchHold(e)){PauseWatchHost(WatchHost(route),e);break;}
                }
            }
        }
        var verdict=EpisodeDurationConsensus.Evaluate(samples);
        string summary=$"{first.Title} S{first.Season} E{first.Episode} · "+verdict.Message;
        if(aniChNote.Length>0)summary+=" · "+aniChNote;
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
            if(WatchHostPaused(OnlineWatchHolds(),WatchHost(option.Route))||option.Media!=null&&WatchMediaHeld(option.Media))continue;
            accepted.Add(option with{Verdict=verdict});
        }
        // Stable sorting preserves the user's provider order within each caption tier.
        return accepted.OrderBy(x=>InspectionRank(PlaybackMark(x.Route,x.Line)))
            .ThenBy(x=>x.Seconds.HasValue?0:1)
            .ThenBy(x=>prior!=null&&x.Route.Source==prior.Route.Source&&x.Line==prior.Line?1:0).ToArray();
    }
}
