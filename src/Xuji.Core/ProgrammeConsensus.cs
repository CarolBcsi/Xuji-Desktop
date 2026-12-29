using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    internal readonly record struct EpisodeConsensus(int? Total,bool Estimated,int Providers){
        // A tie breaker is useful for display, but cannot prove completion.
        internal bool Reliable {get;init;}
    }
    internal readonly record struct EpisodeVote(string Source,int Count,bool Explicit=false);

    // One independent catalogue, one vote. Contradictory explicit figures
    // from the same site cannot break a tie. Do not treat catch-up progress
    // as shortening a series whose release window is still open.
    internal static EpisodeConsensus EpisodeMode(int? bangumi,IEnumerable<EpisodeVote> votes,bool airing){
        if(bangumi is not (>0 and <=99999))bangumi=null;
        var counts=new List<int>();
        foreach(var site in votes.Where(v=>!string.IsNullOrWhiteSpace(v.Source)&&v.Count is >0 and <=99999)
            .GroupBy(v=>v.Source,StringComparer.Ordinal)){
            var direct=site.Where(v=>v.Explicit).Select(v=>v.Count).Distinct().ToArray();
            if(direct.Length==1){counts.Add(direct[0]);continue;}
            if(direct.Length!=0||site.Select(v=>v.Count).Distinct().ToArray() is not [var n])continue;
            if(airing&&n<bangumi)continue;
            counts.Add(n);
        }
        var providers=counts.Count;
        if(bangumi is int standard)counts.Add(standard);
        var ranked=counts.GroupBy(n=>n).OrderByDescending(g=>g.Count())
            .ThenByDescending(g=>g.Key==bangumi).ThenBy(g=>g.Key).ToArray();
        int? selected=ranked.FirstOrDefault()?.Key;
        return new(selected,selected!=bangumi,providers){
            Reliable=selected!=null&&(selected==bangumi||ranked[0].Count()>=2&&
                (ranked.Length==1||ranked[0].Count()>ranked[1].Count()))
        };
    }

    // Only an explicit total attached to the current work's page title.
    // Ignore recommendation lists, "updated to N", and cour offsets.
    internal static int? ProgrammeTitleTotal(string page,string title,int shift)=>ProgrammeHeading(page,title,shift).Total;
    internal static (int? Total,bool? Complete) ProgrammeHeading(string page,string title,int shift){
        if(shift!=0||title.Length==0)return default;
        var head=Regex.Match(page,@"<title\b[^>]*>([^<]+)</title\s*>",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        if(!head.Success||head.Groups[1].Length>512)return default;
        string text=System.Net.WebUtility.HtmlDecode(head.Groups[1].Value).Trim();
        foreach(var start in new[]{title,"《"+title+"》"}){
            if(!text.StartsWith(start,StringComparison.Ordinal))continue;
            string label=text[start.Length..].TrimStart(' ','_','·','-','【','「','(','（','|');
            var match=Regex.Match(label,@"^(?:全|共|总计|總計)\s*([1-9][0-9]{0,4})\s*[集话話]");
            if(match.Success)return (int.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),null);
            if(Regex.IsMatch(label,@"^(?:已?完[结結]|已?完[毕畢]|全[集話话]完)"))return (null,true);
            if(Regex.IsMatch(label,@"^(?:更新[到至中]|[连連][载載]中)"))return (null,false);
        }
        return default;
    }

    internal int? EffectiveEpisodeTotal(string show,int subject,int season)=>ProgrammeTotal(show,subject,season).Total;
    internal bool EstimatedEpisodeTotal(string show,int subject,int season)=>ProgrammeTotal(show,subject,season).Estimated;
    internal EpisodeConsensus ProgrammeTotal(string show,int subject,int season){
        if(subject<=0||season<=0||BangumiFor(show)!=subject||Shows().SingleOrDefault(x=>x.Id==show) is not {} row)return default;
        return ProgrammeTotal(row,subject,season,DateTimeOffset.UtcNow);
    }
    EpisodeConsensus ProgrammeTotal(ShowRow row,int subject,int season,DateTimeOffset now){
        if(subject<=0||season<=0||BangumiFor(row.Id)!=subject)return default;
        InitShelf();
        if(BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||WatchSeason(row,entry)!=season)return default;
        var bgm=DeclaredEpisodes(subject);
        TrackProof? proof;
        try{proof=Proof(row.Id);}catch(System.Text.Json.JsonException){proof=null;}
        return VoteForProgramme(row,subject,season,now,bgm,proof);
    }
    EpisodeConsensus VoteForProgramme(ShowRow row,int subject,int season,DateTimeOffset now,int? bgm,TrackProof? proof){
        if(proof!=null&&(proof.Subject!=subject||proof.Season!=season||proof.Title!=row.Site||proof.At>now))proof=null;
        var air=proof?.Air??[];
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var window=new EpisodeWindow(air,today);
        bool airing=air.Any(a=>!window.Allows(a.Episode));
        var votes=new List<EpisodeVote>();
        void Observe(string id,IEnumerable<int> numbers,int? declared=null,bool? complete=null){
            var regular=numbers.Where(window.Allows).Distinct().Order().ToArray();
            if(regular.Length==0)return;
            if(declared is >0 and <=99999&&declared>=regular[^1])votes.Add(new(id,declared.Value,true));
            else if(regular.Length==regular[^1]&&!(complete==false&&regular.Length<bgm))
                votes.Add(new(id,regular.Length,complete==true));
        }
        if(proof is {Sites.Length:>0}&&now-proof.At<=TimeSpan.FromHours(8)){
            var providers=SeasonProviders(row.Id,season).Where(x=>x.Enabled).ToDictionary(x=>x.Id);
            var exact=SourceCandidates(row.Id,season).Where(h=>h.Bound&&h.Verdict=="精确")
                .ToLookup(h=>(h.Provider,h.Title,CatalogWorkKey(h.Link)));
            var routes=SourceOptions(row.Id,season).ToLookup(r=>r.Source);
            foreach(var s in proof.Sites){
                if(s is not {Selected.Length:>0,Numbers.Length:>0,Lines:not null,ObservedAt:{} at,CatalogWork.Length:64}||
                   at>proof.At||now-at>TimeSpan.FromHours(8)||s.NeedsVerification)continue;
                if(s.CatalogSource!=""){
                    if(providers.TryGetValue(s.CatalogSource,out var provider))
                        Observe(CatalogIdentity(provider),CatalogEpisodes(row,season,s,now).Intersect(s.Numbers),s.ProgrammeTotal,s.ProgrammeComplete);
                    continue;
                }
                if(exact[(s.Provider,s.ExactTitle,s.CatalogWork)].ToArray() is not [var hit]||
                   !providers.TryGetValue(hit.Source,out var site)||hit.Source=="AniCh"&&!s.AniChScreened)continue;
                var selected=s.Selected.Intersect(s.Numbers).ToHashSet();
                Observe(CatalogIdentity(site),routes[hit.Source].Where(r=>!r.Attachment&&r.Title==s.ExactTitle&&
                    r.Original>0&&r.Original==r.Episode-s.Shift&&selected.Contains(r.Episode)&&
                    !string.IsNullOrWhiteSpace(r.Line)&&s.Lines.GetValueOrDefault(r.Episode,s.Line)==r.Line&&
                    !PlaybackLineBlocklist.Listed(r.Source,r.Line)&&!EditionTags.Classify(r.Title,r.Line).Extra)
                    .Select(r=>r.Episode),s.ProgrammeTotal,s.ProgrammeComplete);
            }
        }
        Observe(MikanId,ReadMikanCatalog(row,season,subject,now));
        foreach(var site in AnimekoObservations(row,season,subject,now))Observe(site.Source,site.Episodes);
        return EpisodeMode(bgm,votes,airing);
    }
}
