using System.Globalization;

namespace Xuji.Core;

internal sealed record AniChWatchWork(long Id,string Title,int[] Episodes){
    internal string Link=>"AniCh-"+Id.ToString(CultureInfo.InvariantCulture);
}

// Only the label and the measured duration may be used in reports or receipts.
internal sealed record AniChWatchLine(string Line,PlayMedia Media,double? Seconds,AniChLine Origin){
    public override string ToString()=>Line;
}

public sealed partial class Store {
    internal static string AniChWatchHost=>new Uri(AniChClient.Origin).IdnHost;
    internal static bool AniChSimplified(AniChLine line)=>
        AutomaticEligible(EditionTags.Classify("",line.Caption+" "+line.Source+" "+line.Type));

    void AniChWatchGuard(Action guard,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        guard();
        if(!SourceDownloadAllowed("AniCh"))throw new InvalidOperationException(AniChGrantNeeded);
        if(WatchHostPaused(OnlineWatchHolds(),AniChWatchHost)||
           FeedPauses().Any(p=>p.Source=="AniCh"||p.Host.Equals(AniChWatchHost,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("AniCh 已暂停，待复核。");
    }

    // Use the same saved login as the desktop. A login change invalidates the
    // outstanding response. No account information travels to the media host.
    async Task<T> AniChWatchQuery<T>(Action guard,CancellationToken ct,Func<string,Action,Task<T>> read){
        AniChWatchGuard(guard,ct);
        var login=AniChAccount()??throw new InvalidOperationException("请先在桌面登录 AniCh。");
        void Check(){
            guard();
            if(AniChAccount()!=login)throw new InvalidOperationException("AniCh 登录已变化，请重新核对。");
        }
        T result;
        try{result=await read(login.Token,Check).ConfigureAwait(false);}
        catch(InvalidDataException ex)when(ex.Message.Contains("HTTP 429")){
            throw new PlayRateLimitedException(TimeSpan.Zero);
        }
        catch(InvalidDataException ex)when(ex.Message.Contains("登录已失效")||ex.Message.Contains("返回网页")){
            throw new InvalidDataException("AniCh 登录或站点验证待复核，暂停本轮请求。");
        }
        AniChWatchGuard(Check,ct);
        return result;
    }

    internal Task<AniChWatchWork> AniChWatchWorkAsync(string show,int season,Action guard,CancellationToken ct)=>
        AniChWatchQuery(guard,ct,(login,check)=>AniChWatchWorkCoreAsync(show,season,check,ct,
            (keyword,cursor)=>AniChClient.SearchPageAsync(keyword,cursor,login,ct),
            id=>AniChClient.EpisodesAsync(id,login,ct)));

    internal async Task<AniChWatchWork> AniChWatchWorkCoreAsync(string show,int season,Action guard,CancellationToken ct,
        Func<string,long,Task<AniChItem[]>> search,Func<long,Task<AniChEpisode[]>> episodes){
        void Check()=>AniChWatchGuard(guard,ct);
        Check();
        var owner=ShelfShow(show,season);
        var (names,year)=CandidateNames(show,season);
        var prior=SourceCandidates(show,season).Where(x=>x.Source=="AniCh"&&x.Bound).ToArray();
        var keyword=SearchSpellings(owner,null,season)[0];
        // Avoid a separate generic search term such as “第三季”. Only trim
        // an independently recognisable season after a substantial Han title.
        // Full titles (including the season) remain mandatory for matching.
        var parsed=SourceMatching.Parse(keyword);
        int split=keyword.IndexOfAny([' ','　']);
        if(split>=4&&parsed.Season==season&&parsed.Year==0&&parsed.Part==0&&
           keyword[..split].All(c=>c is >= '\u3400' and <= '\u9fff')&&
           SourceMatching.Normalize(keyword[..split])==parsed.Key)
            keyword=keyword[..split];
        AniChItem? exact=null;
        long cursor=0;
        var seen=new Dictionary<long,string>();
        do{
            Check();
            var hits=await search(keyword,cursor).ConfigureAwait(false);
            Check();
            int before=seen.Count;
            foreach(var hit in hits){
                if(hit.Id<=0)continue;
                if(!seen.TryAdd(hit.Id,hit.Title)){
                    if(seen[hit.Id]!=hit.Title)throw new InvalidDataException("AniCh 同一作品编号返回不同标题，请核对。");
                    continue;
                }
                if(SourceMatching.Classify(hit.Title,names,season,year)!="精确")continue;
                if(exact!=null)
                    throw new InvalidDataException("AniCh 有多个精确匹配，请人工核对作品。");
                exact=hit;
            }
            // As in AniChWindow.LoadMore, consume the whole final page before
            // stopping on a repeated cursor, even if the page added some IDs.
            if(seen.Count>500)throw new InvalidDataException("AniCh 搜索结果超过 500 项，请人工确认。");
            if(seen.Count==before||cursor==hits[^1].Id)break;
            if(hits[^1].Id<=0)throw new InvalidDataException("AniCh 搜索分页编号无效，请人工确认。");
            cursor=hits[^1].Id;
        }while(true);
        if(exact==null)throw new InvalidDataException("AniCh 未找到唯一精确匹配。");
        var work=new AniChWatchWork(exact.Id,exact.Title,[]);
        if(prior.Any(x=>x.Link!=work.Link||x.Title!=work.Title||x.Verdict!="精确"))
            throw new InvalidDataException("AniCh 原绑定与本次匹配不符，请核对。");
        Check();
        var rows=await episodes(work.Id).ConfigureAwait(false);
        Check();
        var numbers=rows.Where(x=>x.Number is >=1 and <=99999).Select(x=>(int)x.Number).Distinct().Order().ToArray();
        if(numbers.Length==0)throw new InvalidDataException("AniCh 未返回有效集号。");
        return work with{Episodes=numbers};
    }

    internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(SourceRoute route,Action guard,CancellationToken ct,
        Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null){
        if(route.Source!="AniCh"||route.Attachment||route.Original is <1 or >99999)
            throw new InvalidDataException("AniCh 线路与分集不符。");
        var hit=AutoBindingChoice(route.Show,route.Season,"AniCh");
        if(hit.Title!=route.Title||!hit.Link.StartsWith("AniCh-",StringComparison.Ordinal)||
           !long.TryParse(hit.Link.AsSpan(6),NumberStyles.None,CultureInfo.InvariantCulture,out var workId)||
           workId<=0||hit.Link!="AniCh-"+workId.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("AniCh 作品编号与已确认绑定不符。");
        void Check(){
            guard();
            if(!SourceOptions(route.Show,route.Season).Any(x=>SameOrigin(x,route))||
               AutoBindingChoice(route.Show,route.Season,"AniCh")!=hit)
                throw new InvalidOperationException("AniCh 绑定、分集或版本设置已变化。");
        }
        var proof=Proof(route.Show);
        int? seasonal=route.Original>route.Episode&&route.Episode>0&&proof!=null&&
            proof.Subject==BangumiFor(route.Show)&&proof.Season==route.Season&&ProofHasRoute(proof,route)&&
            proof.Air.Count(x=>x.Sort==route.Original||x.Episode==route.Episode)==1&&
            proof.Air.Any(x=>x.Sort==route.Original&&x.Episode==route.Episode)?route.Episode:null;
        var lines=await AniChWatchLinesAsync(workId,hit.Title,route.Original,Check,ct,transport,progress,seasonal).ConfigureAwait(false);
        var rule=CurrentEdition(route.Show,route.Season);
        return lines.Where(x=>PlaybackMark(route,x.Line) is {Language:"简中",Extra:false} mark&&rule.Accepts(mark)).ToArray();
    }

    internal static AniChLine[] MatchAniChEpisode(AniChLine[] lines,int original,int? seasonal){
        // The catalogue and /vod URL can use the global sort number while every
        // row in the response uses the season-local number (e.g. 32 → S3E8).
        if(seasonal is not >0||original<=seasonal||lines.Length==0||lines.Any(r=>r.Episode!=seasonal))return lines;
        return lines.Select(row=>row with{Episode=original}).ToArray();
    }
    internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(long workId,string title,int episode,Action guard,CancellationToken ct,
        Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null,int? seasonal=null){
        if(workId<=0||episode is <1 or >99999||string.IsNullOrWhiteSpace(title))
            throw new InvalidDataException("请先核实 AniCh 作品和集号。");
        return await AniChWatchQuery(guard,ct,async (login,check)=>{
            var episodes=await AniChClient.EpisodesAsync(workId,login,ct).ConfigureAwait(false);
            AniChWatchGuard(check,ct);
            if(!episodes.Any(x=>x.Number==episode))throw new InvalidDataException("AniCh 当前作品未列出该集。");
            var lines=await AniChClient.VodAsync(workId,episode,login,ct).ConfigureAwait(false);
            var normalized=MatchAniChEpisode(lines,episode,seasonal);
            if(!ReferenceEquals(normalized,lines))progress?.Report($"AniCh 连号 {episode} · 线路与 Bangumi 季内第 {seasonal} 集一致");
            return await AniChWatchCandidatesAsync(normalized,title,episode,check,ct,transport,progress).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    internal async Task<AniChWatchLine[]> AniChWatchCandidatesAsync(AniChLine[] lines,string title,int episode,
        Action guard,CancellationToken ct,Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null){
        AniChWatchGuard(guard,ct);
        var choices=new List<AniChWatchLine>();
        var seen=new HashSet<Uri>();
        // /vod/work/episode may omit the row number. It is only unambiguous
        // after confirming the episode list and seeing no conflicting number.
        bool mixed=lines.Any(x=>x.Episode!=0&&x.Episode!=episode);
        var options=AniChLine.ForEpisode(lines,episode);
        if(progress!=null){
            var marks=options.Select(x=>EditionTags.Classify("",x.Caption+" "+x.Source+" "+x.Type))
                .GroupBy(mark=>mark.Extra?"非正片":mark.Language)
                .Select(g=>g.Key+" "+g.Count()).ToArray();
            progress.Report($"AniCh 上游第 {episode} 集 · 返回 {lines.Length} 条 · 同集未拉黑 {options.Length} 条"+
                (marks.Length>0?" · "+string.Join("、",marks):""));
            if(mixed)progress.Report("线路回传集号 · "+string.Join("、",lines.GroupBy(x=>x.Episode)
                .OrderByDescending(g=>g.Count()).Take(8).Select(g=>$"{g.Key}（{g.Count()} 条）")));
        }
        foreach(var row in options.OrderBy(x=>x.LineIndex)){
            if(row.Episode==0&&mixed||row.WorkTitle!=""&&row.WorkTitle!=title||
               !AniChSimplified(row)||row.Media is not {Fragment:""} url)continue;
            var line=row with{WorkTitle=title,Episode=episode};
            var label=$"AniCh #{line.LineIndex} · 简中";
            if(PlaybackLineBlocklist.Listed("AniCh",label)||WatchHostPaused(OnlineWatchHolds(),url.IdnHost)||!seen.Add(url))continue;
            try{HlsDownload.CheckAddress(url);}
            catch(InvalidDataException){continue;}
            var media=new PlayMedia(url,"GET");
            AniChWatchGuard(guard,ct);
            CheckAniChLine(line);
            double? seconds;
            try{
                seconds=await MediaDurationProbe.GetAsync(media,ct,transport).ConfigureAwait(false);
            }catch(Exception ex)when(!ct.IsCancellationRequested&&WatchFailure(ex)){
                AniChWatchGuard(guard,ct);
                if(WatchHold(ex)){
                    PauseWatchHost(url.IdnHost);
                    choices.RemoveAll(x=>x.Media.Url.IdnHost.Equals(url.IdnHost,StringComparison.OrdinalIgnoreCase));
                    progress?.Report(label+(ex is PlayRateLimitedException?" · 媒体站限流，暂停同站线路":" · 媒体站拒绝，暂停同站线路"));
                }else progress?.Report(label+" · 媒体线路不可用");
                continue;
            }
            AniChWatchGuard(guard,ct);
            CheckAniChLine(line);
            if(seconds is not double duration||!EpisodeDurationConsensus.Valid(duration)){
                progress?.Report(label+" · 未测到有效时长，跳过");
                continue;
            }
            choices.Add(new(label,media,duration,line));
            progress?.Report(label+$" · {duration:0.###} 秒");
        }
        AniChWatchGuard(guard,ct);
        return choices.ToArray();
    }
}
