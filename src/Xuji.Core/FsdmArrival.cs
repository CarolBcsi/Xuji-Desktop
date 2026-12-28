using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    // This is an in-memory proposal only. A map never becomes a synthetic RSS
    // subscription, and its revision remains the original route proof.
    sealed record FsdmPlan(SourceRoute Route,SourceCandidate Hit,int Line,ArrivalTicket Ticket,string Stamp);
    static readonly string FsdmHost=new Uri(FsdmOrigin).IdnHost;
    bool FsdmAvailable(SourceCandidate hit){
        var (uri,_)=PublicDetail(hit);
        return hit.Source=="FSDM"&&hit.Bound&&hit.Verdict=="精确"&&uri.IdnHost==FsdmHost&&
            (LegacyFsdmDetail(hit.Show) is not {} legacy||legacy==uri)&&Provider(hit.Source).Enabled&&
            // Even a revoked or link-only feed is a separate explicit decision.
            !AutoFeeds(hit.Show).Any(x=>x.Source==hit.Source&&x.Season==hit.Season)&&
            !OnlineWatchHolds().Contains(FsdmHost,StringComparer.OrdinalIgnoreCase)&&
            !FeedPauses().Any(p=>p.Source==hit.Source||p.Host.Equals(FsdmHost,StringComparison.OrdinalIgnoreCase));
    }
    FsdmPlan? PlanFsdm(SourceRoute route,SourceCandidate hit,DiscoveryEpisode gap,DispatchSettings mode){
        var show=route.Show;
        var season=route.Season;
        if(route.Original!=route.Episode||!Regex.IsMatch(route.Line,@"\A原站线路 [1-9][0-9]{0,4}\z")||
           BangumiFor(show) is not {} subject||BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry||
           !FsdmAvailable(hit))return null;
        var owner=ShelfShow(show,season);
        if(!WatchAllowed(owner,subject,season)||WatchSeason(owner,entry)!=season)return null;
        CurrentChoice(hit);
        var ticket=CheckArrival(gap);
        if(!ArrivalFresh(ticket))return null;
        var stamp=FeedKey(new{database=Path.GetFullPath(db.DataSource),route,hit,ticket,mode,subject,
            epoch=SourcePolicyEpoch(),revision=SubscriptionRevision(show,season),
            review=ReviewEpoch(show,season,route.Episode),policy=BatchPolicy(show,season),
            permission=MigrationTable("mirror_access")?MirrorRevision(show):0});
        return new(route,hit,int.Parse(route.Line.Split(' ')[1]),ticket,stamp);
    }

    EditionMark FsdmEdition(SourceRoute route,FsdmDirect media){
        if(route.Attachment||route.Source!="FSDM"||route.Original!=route.Episode||media.Episode!=route.Episode||
           route.Line!=$"原站线路 {media.Line}"||media.Line is <1 or >99999||media.Slot is <1 or >99999||
           !FeedMonitor.IsDirectMp4(media.Mp4)||!media.Mp4.StartsWith(FsdmOrigin+"/",StringComparison.Ordinal))
            throw new InvalidDataException("原站附件与作品线路、集号或站点不符。");
        var name=Uri.UnescapeDataString(new Uri(media.Mp4).Segments[^1]);
        var mark=AutomaticEdition(route.Source,EditionTags.ForAttachment(route.Title,"",media.Mp4));
        if(!AutomaticEligible(route.Show,route.Season,mark))throw new InvalidDataException("原站附件不符合本季正片和字幕要求。");
        foreach(Match label in Regex.Matches(name,@"第\s*(?<n>[0-9]+)\s*[集话話]|(?:^|[^A-Z0-9])(?:S(?<s>[0-9]+))?EP?[_. -]?(?<n>[0-9]+)(?![A-Z0-9])",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            if(!int.TryParse(label.Groups["n"].Value,out int number)||number!=route.Episode||
               label.Groups["s"].Success&&(!int.TryParse(label.Groups["s"].Value,out int season)||season!=route.Season))
                throw new InvalidDataException("原站文件名与季集不一致。");
        return mark;
    }
    bool UsedFsdmAddress(string mp4){
        if(!MigrationTable("fsdm_arrival"))return false;
        using var q=Cmd("SELECT 1 FROM fsdm_arrival WHERE address=$0",new Uri(mp4).AbsoluteUri);
        return q.ExecuteScalar()!=null;
    }
    bool CurrentFsdmChoice(AutoFeedRoute choice){
        var route=choice.Route;
        var media=choice.Direct!;
        var plan=ReadFeedPlan(route.Show,route.Season,true).Page;
        return plan!=null&&plan.Route==route&&plan.Ticket==choice.Ticket&&choice.Mp4==media.Mp4&&
            choice.Stamp==FeedKey(new{plan.Stamp,media})&&choice.Language==FsdmEdition(route,media).Language&&
            !UsedFsdmAddress(media.Mp4)&&!FeedObservations().Any(x=>x.Mp4!=""&&new Uri(x.Mp4)==new Uri(media.Mp4));
    }
    async Task<AutoFeedRoute> ResolveFsdmArrival(FsdmPlan plan,CancellationToken token,HttpMessageHandler? transport=null){
        if(ReadFeedPlan(plan.Route.Show,plan.Route.Season,true).Page!=plan)
            throw new InvalidOperationException("原站绑定或分集状态已变化。");
        var media=await ResolveFsdmCoreAsync(plan.Hit,plan.Line,plan.Route.Episode,true,transport,token).ConfigureAwait(false);
        var mark=FsdmEdition(plan.Route,media);
        var choice=new AutoFeedRoute(plan.Route,media.Mp4,plan.Ticket,mark.Language,FeedKey(new{plan.Stamp,media}),media);
        if(!CurrentFsdmChoice(choice))throw new InvalidOperationException("原站授权变化或附件已存在其他凭据。");
        return choice;
    }

    void SaveFsdmReceipt(long id,SourceRoute route,FsdmDirect media){
        Exec("""
            CREATE TABLE IF NOT EXISTS fsdm_arrival(
              intake INTEGER PRIMARY KEY,address TEXT UNIQUE NOT NULL,mp4 TEXT NOT NULL,
              line INTEGER NOT NULL,slot INTEGER NOT NULL,proof TEXT NOT NULL)
            """);
        Exec("INSERT INTO fsdm_arrival VALUES($0,$1,$2,$3,$4,$5)",id,new Uri(media.Mp4).AbsoluteUri,
            media.Mp4,media.Line,media.Slot,FeedKey(new{id,route,media}));
    }
    string? FsdmReceipt(IntakeJob job,SourceRoute route){
        if(route.Source!="FSDM"||!MigrationTable("fsdm_arrival")||!ValidOrigin(route,job.Show,job.Season,job.Episode,true)||
           ReadArrival(job.Id,false)?.Gap.Site!=route.Source||
           !FsdmAvailable(AutoBindingChoice(job.Show,job.Season,route.Source)))return null;
        using var q=Cmd("SELECT mp4,line,slot,proof,address FROM fsdm_arrival WHERE intake=$0",job.Id);
        using var r=q.ExecuteReader();
        if(!r.Read())return null;
        var media=new FsdmDirect(job.Episode,r.GetInt32(1),r.GetInt32(2),r.GetString(0));
        if(r.GetString(3)!=FeedKey(new{id=job.Id,route,media}))return null;
        _=FsdmEdition(route,media);
        return r.GetString(4)==new Uri(media.Mp4).AbsoluteUri?media.Mp4:null;
    }
}
