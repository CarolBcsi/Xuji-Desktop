using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

public sealed partial class Store {
    // Store a comparison key rather than an upstream URL. Never restore a player
    // address, media permission or download route from a catalogue observation.
    static string CatalogWorkKey(string work)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(work)));
    internal static string CatalogIdentity(SourceProvider provider)=>
        UsesBangumiCatalog(provider.Name)?FlowId("次元城"):provider.Id;

    internal SourceProvider[] SupplementaryCatalogs(string show,int season){
        var pin=PinnedSource(show,season);
        var order=SeasonProviders(show,season);
        var held=OnlineWatchHolds();
        var pauses=FeedPauses();
        var granted=order.Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)&&(pin==""||pin==p.Id))
            .Select(CatalogIdentity).ToHashSet();
        // A single gap may cost at most one additional public title search and
        // one detail request. Disabled, foreign, account and held hosts stay out.
        return order.Where(p=>p.Enabled&&p.Family=="AnimeFlow"&&(pin==""||pin==p.Id)&&
                !granted.Contains(CatalogIdentity(p))&&SupportsPublicEpisodes(p.Name)&&
                p.Profile is {CaptchaEnabled:false}&&LookupAddress(p,"") is {} lookup&&
                !WatchHostPaused(held,lookup.IdnHost)&&
                !pauses.Any(x=>x.Source==p.Id||WatchHostPaused([x.Host],lookup.IdnHost)))
            .DistinctBy(CatalogIdentity).ToArray();
    }

    internal async Task<SourceCheck?> CheckCatalogGap(ShowRow row,int subject,int season,CalendarEpisode[] air,
        SourceCheck[] observed,Action guard,IProgress<string>? progress,CancellationToken token,
        Func<HttpMessageHandler>? transport=null){
        token.ThrowIfCancellationRequested();
        guard();
        if(!row.Tracking||!row.Download||subject<=0||season<=0||!WatchAllowed(row,subject,season)||
           Control().Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||WatchSeason(row,entry)!=season)
            return null;
        var now=DateTimeOffset.UtcNow;
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var window=new EpisodeWindow(air,today);
        var known=observed.SelectMany(x=>x.Selected).Where(window.Allows).ToHashSet();
        var maximum=known.DefaultIfEmpty().Max();
        // Include holes below a verified higher episode, even with no BGM dates.
        // The range identifies a question to ask; it never establishes a release.
        var wanted=window.Aired.Where(n=>n>maximum).Reverse().Concat(Enumerable.Range(1,maximum).Reverse())
            .Where(n=>!known.Contains(n)&&window.Allows(n));
        int missing=0;
        if(wanted.Any()){
            var received=Intakes().Where(j=>j.Show==row.Id&&j.Season==season&&j.State=="ready"&&File.Exists(j.Source))
                .Select(j=>j.Episode).ToHashSet();
            var rule=ReceptionRule(row.Id,season);
            missing=wanted.FirstOrDefault(n=>!received.Contains(n)&&rule.Includes(n)&&
                !ReadVerifiedPublished(row.Id,season,n)&&!IsReviewBlocked(row.Id,season,n));
        }
        // A contiguous primary source need not be the latest. Even with a
        // nominal total, compare another catalogue when no next date is known. Do
        // not invent episode N+1 or treat a scheduled future item as released.
        bool compareLatest=maximum>0&&window.Allows(maximum+1)&&
            !air.Any(a=>a.Episode>maximum&&!string.IsNullOrEmpty(a.Airdate));
        if(missing==0&&!compareLatest&&(known.Count>0||window.Aired.Length>0||!window.Allows(1)))return null;
        var sources=SupplementaryCatalogs(row.Id,season);
        if(sources.Length==0)return null;
        var prior=Proof(row.Id);
        // An intervening partial refresh may have moved the last catalogue
        // into Recent. It must not reset this source's network cooldown.
        var previous=prior!=null&&prior.Subject==subject&&prior.Season==season&&prior.Title==row.Site?
            (prior.Sites??[]).Concat(prior.Recent??[]).Where(s=>s is {CatalogSource.Length:>0,ObservedAt:{} seen}&&
                seen<=now&&sources.Any(p=>p.Id==s.CatalogSource)).OrderByDescending(s=>s.ObservedAt).FirstOrDefault():null;
        int last=Array.FindIndex(sources,p=>p.Id==previous?.CatalogSource);
        if(last>=0&&previous?.ObservedAt is {} at&&at<=now&&now-at<TimeSpan.FromMinutes(30))
            return previous;
        var selected=sources[(last+1)%sources.Length];
        var detail=missing>0?$"第 {missing} 集缺口":"正片进度";
        progress?.Report($"{row.Site} · {detail} · 只核对 {selected.Name} 公开目录");
        var result=await InspectSourcesCore(row.Id,season,transport??(()=>new WatchHandler(this,guard,catalogRequest:true)),
            null,token,air,onlySource:selected.Id).ConfigureAwait(false);
        guard();
        var check=result.Single() with{CatalogSource=selected.Id,ObservedAt=DateTimeOffset.UtcNow};
        if((check.NeedsVerification||WatchDenied(check.Search)||WatchDenied(check.Detail))&&
           LookupAddress(selected,"") is {} uri)
            PauseWatchHost(uri.IdnHost,check.Search+" "+check.Detail);
        return check;
    }

    // Validate a review-only observation against today's exact binding or
    // unambiguous title, pin and episode line. A search hit alone is insufficient.
    IEnumerable<int> CatalogEpisodes(ShowRow row,int season,SourceCheck check,DateTimeOffset now){
        if(check is not {CatalogSource.Length:>0,CatalogWork.Length:64,ExactTitle.Length:>0,
               Selected.Length:>0,Lines:not null,ObservedAt:{} at}||at>now||now-at>TimeSpan.FromHours(8))yield break;
        var p=SeasonProviders(row.Id,season).FirstOrDefault(x=>x.Id==check.CatalogSource&&x.Enabled&&x.Name==check.Provider);
        if(p==null||LookupAddress(p,"")==null||!SupportsPublicEpisodes(p.Name))yield break;
        var pin=PinnedSource(row.Id,season);
        if(pin!=""&&pin!=p.Id)yield break;
        var bound=SourceCandidates(row.Id,season).Where(c=>c.Source==p.Id&&c.Bound).ToArray();
        if(bound.Length>1||bound.Length==1&&(bound[0].Verdict!="精确"||bound[0].Title!=check.ExactTitle||
            CatalogWorkKey(bound[0].Link)!=check.CatalogWork))yield break;
        var (names,year)=CandidateNames(row.Id,season);
        if(SourceMatching.Classify(check.ExactTitle,names,season,year)!="精确")yield break;
        var rule=CurrentEdition(row.Id,season);
        foreach(var n in check.Selected){
            string line=check.Lines.GetValueOrDefault(n,check.Line);
            if(string.IsNullOrWhiteSpace(line)||PlaybackLineBlocklist.Listed(p.Id,line))continue;
            var mark=AutomaticEdition(p.Id,EditionTags.Classify(check.ExactTitle,line));
            if(!mark.Extra&&rule.Accepts(mark))yield return n;
        }
    }
}
