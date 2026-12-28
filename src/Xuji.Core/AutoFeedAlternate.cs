namespace Xuji.Core;

public sealed partial class Store {
    // A catalog gap and the attachment that fills it have separate owners.
    // Never rewrite the gap's site, nor use a feed to infer a missing episode.
    AutoFeedRoute? ReadAlternate(FsdmPlan primary){
        AutoFeedRoute? result=null;
        ReadHome(()=>{
            var a=primary.Route;
            if(SelectFeedRoute(a.Show,a.Season,true).Item2==primary)
                result=SelectAlternate(primary);
        });
        return result;
    }
    AutoFeedRoute? SelectAlternate(FsdmPlan primary){
        var a=primary.Route;
        var show=a.Show;int season=a.Season;
        if(PinnedSource(show,season)!=""||primary.Ticket.Gap.Site!="FSDM")return null;
        var options=SourceOptions(show,season).Where(o=>o.Episode==a.Episode).ToArray();
        if(options.Length<2||!SameOrigin(a,options[0]))return null;
        var entries=FeedObservations();
        var grants=AutoFeeds(show).Where(x=>x.Season==season&&x.Download&&x.Url!="").ToArray();
        var health=HealthSnapshot().Rows.Where(x=>x.Show==show&&x.Season==season)
            .GroupBy(x=>x.Source).ToDictionary(g=>g.Key,g=>g.MaxBy(x=>x.Id)!.Result);
        var edition=CurrentEdition(show,season);
        AutoFeedRoute? traditional=null;
        foreach(var candidate in options.Skip(1)){
            if(!SourceDownloadAllowed(candidate.Source))continue;
            if(!candidate.Attachment||candidate.Source=="FSDM"||health.GetValueOrDefault(candidate.Source)=="待复核")continue;
            var grant=grants.SingleOrDefault(x=>x.Source==candidate.Source);
            if(grant==null||!candidate.Revision.StartsWith("rss:",StringComparison.Ordinal))continue;
            var bound=AutoBindingChoice(show,season,candidate.Source);
            var matches=entries.Where(x=>x.Show==show&&x.Season==season&&x.Episode==a.Episode&&x.Source==candidate.Source).ToArray();
            if(matches.Length!=1)return null;
            var entry=matches.Single();
            if(!FeedMonitor.IsDirectMp4(entry.Mp4)||!AutoFeedAllowed(bound,entry,candidate.Revision,DateTimeOffset.UtcNow))continue;
            var mark=AutomaticEdition(candidate.Source,EditionTags.ForAttachment(candidate.Title,entry.Title,entry.Mp4));
            if(!AutomaticEligible(mark)||!edition.Accepts(mark))continue;
            if(UsedFsdmAddress(entry.Mp4)||entries.Any(x=>x.Mp4==entry.Mp4&&(x.Show,x.Season,x.Episode)!=(show,season,a.Episode)))return null;
            var route=candidate with{BatchPolicy=BatchPolicy(show,season)};
            var stamp=FeedKey(new{primary.Stamp,route,entry,bound,grant.Key});
            var alternate=new AutoFeedRoute(route,entry.Mp4,primary.Ticket,mark.Language,stamp){PrimaryStamp=primary.Stamp};
            if(WatchRank(mark)==0)return alternate;
            traditional??=alternate;
        }
        return traditional;
    }
    bool CurrentAlternate(AutoFeedRoute choice){
        var route=choice.Route;
        var plan=ReadFeedPlan(route.Show,route.Season,true).Page;
        return plan!=null&&plan.Stamp==choice.PrimaryStamp&&plan.Ticket==choice.Ticket&&
            ReadAlternate(plan) is {} current&&current.Route==route&&current.Mp4==choice.Mp4&&current.Stamp==choice.Stamp;
    }
    void SaveAlternateReceipt(long id,AutoFeedRoute choice){
        var route=choice.Route;
        var grant=AutoFeeds(route.Show).Single(x=>x.Season==route.Season&&x.Source==route.Source);
        Exec("""
            CREATE TABLE IF NOT EXISTS feed_alternate(
                intake INTEGER PRIMARY KEY,catalog TEXT NOT NULL,grant_key TEXT NOT NULL,proof TEXT NOT NULL)
            """);
        var catalog=choice.PrimaryStamp!;
        Exec("INSERT INTO feed_alternate VALUES($0,$1,$2,$3)",id,catalog,grant.Key,
            FeedKey(new{id,catalog,route,grant.Key,choice.Mp4}));
    }
    bool AlternateVerified(IntakeJob job,SourceRoute route){
        if(job.Site!="FSDM"||route.Source==job.Site||!route.Attachment||route.BatchPolicy==null||
            !MigrationTable("feed_alternate")||ReadArrival(job.Id,false)?.Gap.Site!=job.Site||
            !ValidOrigin(route,job.Show,job.Season,job.Episode,true))return false;
        var grant=AutoFeeds(job.Show).SingleOrDefault(x=>x.Source==route.Source&&x.Season==job.Season);
        if(grant==null||!grant.Download||grant.Url==""||grant.Binding!=AutoBinding(AutoBindingChoice(job.Show,job.Season,route.Source)))return false;
        var entry=FeedObservations().SingleOrDefault(x=>x.Source==route.Source&&x.Show==job.Show&&x.Season==job.Season&&x.Episode==job.Episode);
        if(entry==null||!FeedMonitor.IsDirectMp4(entry.Mp4)||new Uri(entry.Mp4).IdnHost!=new Uri(grant.Url).IdnHost)return false;
        using var q=Cmd("SELECT catalog,proof FROM feed_alternate WHERE intake=$0 AND grant_key=$1",job.Id,grant.Key);
        using var r=q.ExecuteReader();
        if(!r.Read())return false;
        var catalog=r.GetString(0);
        return r.GetString(1)==FeedKey(new{id=job.Id,catalog,route,grant.Key,entry.Mp4});
    }
}

