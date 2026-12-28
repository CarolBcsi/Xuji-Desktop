using System.Globalization;

namespace Xuji.Core;

internal sealed record AniChWatchWork(long Id,string Title,int[] Episodes){
    internal string Link=>"AniCh-"+Id.ToString(CultureInfo.InvariantCulture);
    internal DateTimeOffset? MatchedAt {get;init;}
    internal DateTimeOffset? ObservedAt {get;init;}
    internal AniChCatalog? Catalog {get;init;}
    internal bool IncludesFresh(int episode,DateTimeOffset now)=>ObservedAt is {} at&&at<=now&&
        now-at<=TimeSpan.FromMinutes(10)&&Episodes.Contains(episode);
}

// Only the label and the measured duration may be used in reports or receipts.
internal sealed record AniChWatchLine(string Line,PlayMedia Media,double? Seconds,AniChLine Origin){
    public override string ToString()=>Line;
}

public sealed partial class Store {
    internal static string AniChWatchHost=>new Uri(AniChClient.Origin).IdnHost;
    internal static EditionMark AniChMark(AniChLine line){
        // A single explicit dual-language label is valid. Two independent
        // fields disagreeing on the script cannot prove dual subtitles.
        var all=EditionTags.Classify("",line.Caption+" "+line.Source+" "+line.Type);
        var caption=EditionTags.Classify("",line.Caption);
        var origin=EditionTags.Classify("",line.Source+" "+line.Type);
        if(caption.Language is "简中" or "繁中"&&origin.Language is "简中" or "繁中"&&caption.Language!=origin.Language)
            return new("冲突",all.Extra,"线路字幕标识不一致");
        return all;
    }
    internal static bool AniChSimplified(AniChLine line)=>AniChMark(line) is {Extra:false,Language:"简中"};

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
            var delay=WatchCatalogBackoff.Of(ex)?.RetryAt-DateTimeOffset.UtcNow;
            throw new PlayRateLimitedException(delay>TimeSpan.Zero?delay.Value:TimeSpan.Zero);
        }
        catch(InvalidDataException ex)when(ex.Message.Contains("登录已失效")||ex.Message.Contains("返回网页")){
            throw new InvalidDataException("AniCh 登录或站点验证待复核，暂停本轮请求。");
        }
        AniChWatchGuard(Check,ct);
        return result;
    }

    internal Task<AniChWatchWork> AniChWatchWorkAsync(string show,int season,Action guard,CancellationToken ct)=>
        AniChWatchQuery(guard,ct,(login,check)=>AniChWatchWorkCoreAsync(show,season,check,ct,
            (keyword,cursor)=>ReadAniChMetadata(()=>AniChClient.SearchPageAsync(keyword,cursor,login,ct),check,ct),
            id=>ReadAniChMetadata(()=>AniChClient.EpisodesAsync(id,login,ct),check,ct)));

    internal async Task<AniChWatchWork> AniChWatchWorkCoreAsync(string show,int season,Action guard,CancellationToken ct,
        Func<string,long,Task<AniChItem[]>> search,Func<long,Task<AniChEpisode[]>> episodes){
        void Check()=>AniChWatchGuard(guard,ct);
        Check();
        async Task<AniChWatchWork> Refresh(AniChWatchWork work){
            Check();
            var rows=await episodes(work.Id).ConfigureAwait(false);
            Check();
            var now=DateTimeOffset.UtcNow;
            var catalog=AniChEpisode.Index(rows,now);
            if(catalog.Numbers.Length==0)throw new InvalidDataException("AniCh 暂无可用正片。"+catalog.Summary);
            return work with{Episodes=catalog.Numbers,ObservedAt=now,Catalog=catalog};
        }
        if(RecentAniChCatalog(show,season,DateTimeOffset.UtcNow) is {} cached)
            return await Refresh(cached).ConfigureAwait(false);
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
        var work=new AniChWatchWork(exact.Id,exact.Title,[]){MatchedAt=DateTimeOffset.UtcNow};
        if(prior.Any(x=>x.Link!=work.Link||x.Title!=work.Title||x.Verdict!="精确"))
            throw new InvalidDataException("AniCh 原绑定与本次匹配不符，请核对。");
        return await Refresh(work).ConfigureAwait(false);
    }

    internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(SourceRoute route,Action guard,CancellationToken ct,
        Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null,AniChCandidateAudit? audit=null){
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
        var lines=await AniChWatchLinesAsync(workId,hit.Title,route.Original,Check,ct,transport,progress,seasonal,route,audit).ConfigureAwait(false);
        var rule=CurrentEdition(route.Show,route.Season);
        var accepted=lines.Where(x=>CanStageLine("AniCh",AniChMark(x.Origin))&&rule.Accepts(AniChMark(x.Origin))).ToArray();
        if(audit!=null)audit.Edition+=lines.Length-accepted.Length;
        return accepted;
    }

    internal static AniChLine[] MatchAniChEpisode(AniChLine[] lines,int original,int? seasonal){
        // The catalogue and /vod URL can use the global sort number while every
        // row in the response uses the season-local number (e.g. 32 → S3E8).
        if(seasonal is not >0||original<=seasonal||lines.Length==0||lines.Any(r=>r.Episode!=seasonal))return lines;
        return lines.Select(row=>row with{Episode=original}).ToArray();
    }
    internal async Task<AniChWatchLine[]> AniChWatchLinesAsync(long workId,string title,int episode,Action guard,CancellationToken ct,
        Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null,int? seasonal=null,SourceRoute? route=null,
        AniChCandidateAudit? audit=null){
        if(workId<=0||episode is <1 or >99999||string.IsNullOrWhiteSpace(title))
            throw new InvalidDataException("请先核实 AniCh 作品和集号。");
        return await AniChWatchQuery(guard,ct,async (login,check)=>{
            var now=DateTimeOffset.UtcNow;
            var known=route==null?null:RecentAniChCatalog(route.Show,route.Season,now);
            if(known==null||known.Id!=workId||known.Title!=title||!known.IncludesFresh(episode,now)){
                var episodes=await ReadAniChMetadata(()=>AniChClient.EpisodesAsync(workId,login,ct),check,ct).ConfigureAwait(false);
                AniChWatchGuard(check,ct);
                var fresh=AniChEpisode.Index(episodes,DateTimeOffset.UtcNow);
                if(!fresh.Numbers.Contains(episode)){
                    var reason=fresh.Rows.SingleOrDefault(x=>x.Number==episode)?.Issue(DateTimeOffset.UtcNow);
                    throw new InvalidDataException(string.IsNullOrEmpty(reason)?"AniCh 当前作品未列出该集。":$"AniCh 本集{reason}。");
                }
            }
            var lines=await ReadAniChMetadata(()=>AniChClient.VodAsync(workId,episode,login,ct),check,ct).ConfigureAwait(false);
            var normalized=MatchAniChEpisode(lines,episode,seasonal);
            if(!ReferenceEquals(normalized,lines))progress?.Report($"AniCh 连号 {episode} · 线路与 Bangumi 季内第 {seasonal} 集一致");
            return await AniChWatchCandidatesAsync(normalized,title,episode,check,ct,transport,progress,audit,route).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    internal async Task<AniChWatchLine[]> AniChWatchCandidatesAsync(AniChLine[] lines,string title,int episode,
        Action guard,CancellationToken ct,Func<HttpMessageHandler>? transport=null,IProgress<string>? progress=null,
        AniChCandidateAudit? audit=null,SourceRoute? route=null){
        AniChWatchGuard(guard,ct);
        var choices=new List<AniChWatchLine>();
        var seen=new HashSet<Uri>();
        // /vod/work/episode may omit the row number. It is only unambiguous
        // after confirming the episode list and seeing no conflicting number.
        bool mixed=lines.Any(x=>x.Episode!=0&&x.Episode!=episode);
        var options=AniChLine.ForEpisode(lines,episode);
        audit??=new();
        audit.Received=true;
        audit.Returned=lines.Length;
        audit.WrongEpisode=lines.Count(x=>x.Episode!=0&&x.Episode!=episode);
        audit.Blocked=lines.Length-audit.WrongEpisode-options.Length;
        if(progress!=null){
            var marks=options.Select(x=>EditionTags.Classify("",x.Caption+" "+x.Source+" "+x.Type))
                .GroupBy(mark=>mark.Extra?"非正片":mark.Language)
                .Select(g=>g.Key+" "+g.Count()).ToArray();
            progress.Report($"AniCh 上游第 {episode} 集 · 返回 {lines.Length} 条 · 同集未拉黑 {options.Length} 条"+
                (marks.Length>0?" · "+string.Join("、",marks):""));
            if(mixed)progress.Report("线路回传集号 · "+string.Join("、",lines.GroupBy(x=>x.Episode)
                .OrderByDescending(g=>g.Count()).Take(8).Select(g=>$"{g.Key}（{g.Count()} 条）")));
        }
        // A reply can contain dozens of unlabelled rows. Rotate a bounded
        // number through real inspection, keeping all eligible named lines.
        bool allowProbe=MayInspectUnknown("AniCh",new("未知",false,""));
        var edition=route==null?null:CurrentEdition(route.Show,route.Season);
        var prepared=new List<(AniChLine Line,EditionMark Caption,string Label,PlayMedia Media)>();
        var holds=OnlineWatchHolds();
        foreach(var row in options.OrderBy(x=>InspectionRank(AniChMark(x))).ThenBy(x=>x.LineIndex)){
            if(row.Episode==0&&mixed){audit.WrongEpisode++;continue;}
            if(row.WorkTitle!=""&&row.WorkTitle!=title){audit.WrongWork++;continue;}
            var caption=AniChMark(row);
            if(!CanWatch(caption)){
                if(caption.Extra){audit.Extras++;continue;}
                if(caption.Language=="冲突"){audit.Conflict++;continue;}
                if(caption.Language!="未知"){audit.Subtitle++;continue;}
                if(!allowProbe){audit.Unlabelled++;continue;}
            }
            if(edition!=null&&!edition.Accepts(caption)){audit.Edition++;continue;}
            if(row.Media is not {Fragment:""} url){audit.InvalidAddress++;continue;}
            var line=row with{WorkTitle=title,Episode=episode};
            var label=$"AniCh #{line.LineIndex} · {caption.Language}";
            if(PlaybackLineBlocklist.Listed("AniCh",label)){audit.Blocked++;continue;}
            if(WatchHostPaused(holds,url.IdnHost)){audit.MediaHeld++;continue;}
            if(!seen.Add(url)){audit.Duplicate++;continue;}
            try{HlsDownload.CheckAddress(url);}
            catch(InvalidDataException){audit.InvalidAddress++;continue;}
            var media=new PlayMedia(url,"GET");
            if(route!=null&&WatchMediaCooling(route,line.StableAdLine,media,DateTimeOffset.UtcNow)){audit.Cooling++;continue;}
            prepared.Add((line,caption,label,media));
        }
        // Rotate only viable rows. A missing or newly held URL must not consume
        // either of the two unlabelled transfers. Bound failed probe retries too.
        var unmarked=prepared.Where(x=>x.Caption.Language=="未知").ToArray();
        int shift=unmarked.Length==0?0:(int)((DateTimeOffset.UtcNow.ToUnixTimeSeconds()/600)*2%unmarked.Length);
        var probes=prepared.Where(x=>x.Caption.Language!="未知")
            .Concat(unmarked.Skip(shift)).Concat(unmarked.Take(shift)).OrderBy(x=>InspectionRank(x.Caption));
        int attempts=0;
        foreach(var (line,caption,label,media) in probes){
            AniChWatchGuard(guard,ct);
            var url=media.Url;
            if(WatchHostPaused(OnlineWatchHolds(),url.IdnHost)){audit.MediaHeld++;continue;}
            if(caption.Language=="未知"&&(choices.Count(c=>AniChMark(c.Origin).Language=="未知")>=2||++attempts>4)){
                audit.Deferred++;continue;
            }
            CheckAniChLine(line);
            double? seconds;
            MediaDurationProbe.Failure? reason=null;
            try{
                seconds=await MediaDurationProbe.ReadAsync(media,ct,transport,x=>reason=x).ConfigureAwait(false);
            }catch(Exception ex)when(!ct.IsCancellationRequested&&WatchFailure(ex)){
                AniChWatchGuard(guard,ct);
                if(WatchHold(ex)){
                    PauseWatchHost(url.IdnHost,ex);
                    audit.MediaHeld+=1+choices.RemoveAll(x=>x.Media.Url.IdnHost.Equals(url.IdnHost,StringComparison.OrdinalIgnoreCase));
                    progress?.Report(label+(ex is PlayRateLimitedException?" · 媒体站限流，暂停同站线路":" · 媒体站拒绝，暂停同站线路"));
                }else{audit.Failed++;progress?.Report(label+" · 媒体线路不可用");}
                continue;
            }
            AniChWatchGuard(guard,ct);
            CheckAniChLine(line);
            if(seconds is not double duration||!EpisodeDurationConsensus.Valid(duration)){
                if(reason==MediaDurationProbe.Failure.NotFound){
                    audit.Failed++;
                    if(route!=null)RememberMissingMedia(route,line.StableAdLine,media,DateTimeOffset.UtcNow);
                    progress?.Report(label+" · HTTP 404，跳过该地址");
                    continue;
                }
                if(reason==MediaDurationProbe.Failure.Timeout)audit.TimedOut++;
                else if(reason==MediaDurationProbe.Failure.Read)audit.Failed++;
                else audit.NoDuration++;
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
