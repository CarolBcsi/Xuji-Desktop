using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// One calendar guard for the progress views, downloads and targeted repairs.
// If a site lists future placeholders, an undated higher number cannot bypass
// the first scheduled episode which has not aired yet.
internal sealed class EpisodeWindow {
    readonly HashSet<int> invalid=[];
    readonly int upper;
    internal int[] Aired {get;}
    internal EpisodeWindow(CalendarEpisode[] air,DateOnly today,int? declared=null){
        upper=declared is >0 and <=99999?declared.Value:99999;
        var seen=new HashSet<int>();
        var aired=new HashSet<int>();
        foreach(var item in air){
            if(item is not {Episode:>0 and <=99999})continue;
            int ep=item.Episode;
            if(!seen.Add(ep))invalid.Add(ep);
            if(item.Airdate=="")continue;
            if(!DateOnly.TryParseExact(item.Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                invalid.Add(ep);
            else if(date>today)upper=Math.Min(upper,ep-1);
            else aired.Add(ep);
        }
        Aired=aired.Where(Allows).Order().ToArray();
    }
    internal bool Allows(int episode)=>episode>0&&episode<=upper&&!invalid.Contains(episode);
}

internal sealed record EpisodeCoverage(int[] Aired,int[] Available,int? TotalEpisodes){
    internal bool TotalEstimated {get;init;}
    internal int[] Mikan {get;init;}=[];
    internal AnimekoObservation[] Animeko {get;init;}=[];
    internal int? SourceLatest=>Available.Length>0?Available[^1]:null;
    internal int? UpdatedThrough=>TotalEpisodes!=null&&Aired.Length>0?Math.Max(Aired[^1],SourceLatest??0):
        SourceLatest??(Aired.Length>0?Aired[^1]:null);
}

public sealed partial class Store {
    // Optional, independently cached subject metadata. The episodes API returns
    // a row count and can include placeholders, never use that as the total.
    bool EpisodeMetadataDue(int subject){
        if(!MigrationTable("bangumi_episode_meta"))return true;
        using var q=Cmd("SELECT total,checked FROM bangumi_episode_meta WHERE subject=$0",subject);
        using var r=q.ExecuteReader();
        if(!r.Read())return true;
        long age=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-r.GetInt64(1);
        return age<0||age>=(r.IsDBNull(0)?86400:7*86400);
    }
    void RecordEpisodeMetadata(int subject,int? total){
        Exec("""
            CREATE TABLE IF NOT EXISTS bangumi_episode_meta(
                subject INTEGER PRIMARY KEY,total INTEGER,checked INTEGER NOT NULL)
            """);
        Exec("INSERT OR REPLACE INTO bangumi_episode_meta VALUES($0,NULLIF($1,0),$2)",subject,total??0,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }
    internal int? DeclaredEpisodes(int subject){
        if(subject<=0||!MigrationTable("bangumi_episode_meta"))return null;
        using var q=Cmd("SELECT total FROM bangumi_episode_meta WHERE subject=$0",subject);
        return q.ExecuteScalar() is long count and >0 and <=99999?(int)count:null;
    }

    // A higher number never opens holes below it. Only current, exact, bound
    // programme mappings qualify, not Recent, raw catalogue numbers or filenames.
    internal HashSet<int> ConfirmedAdditionalEpisodes(ShowRow row,int subject,int season,int? declared,DateTimeOffset now){
        HashSet<int> confirmed=[];
        if(declared is not int total||!row.Tracking||season<=0||BangumiFor(row.Id)!=subject||
           Proof(row.Id) is not {Sites.Length:>0} proof||proof.Title!=row.Site||proof.Subject!=subject||
           proof.Season!=season||proof.At>now||now-proof.At>TimeSpan.FromHours(8)||
           !proof.Sites.Any(s=>s is {Selected.Length:>0}&&s.Selected.Any(n=>n>total)))return confirmed;
        InitShelf();
        if(BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||WatchSeason(row,entry)!=season)return confirmed;
        var window=new EpisodeWindow(proof.Air,DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime));
        var exact=SourceCandidates(row.Id,season).Where(h=>h.Bound&&h.Verdict=="精确")
            .ToLookup(h=>(h.Source,h.Provider,h.Title),h=>CatalogWorkKey(h.Link));
        foreach(var route in SourceOptions(row.Id,season)){
            if(route.Episode<=total||!window.Allows(route.Episode)||route.Original<=0||route.Attachment||
               !WatchSupported(route.Source)||string.IsNullOrWhiteSpace(route.Line)||
               PlaybackLineBlocklist.Listed(route.Source,route.Line)||EditionTags.Classify(route.Title,route.Line).Extra)continue;
            if(exact[(route.Source,route.Provider,route.Title)].ToArray() is not [var work])continue;
            if(proof.Sites.Any(s=>s is {CatalogSource:"",ObservedAt:{} at,Numbers:not null,Selected:not null,Lines:not null}&&
                at<=proof.At&&now-at<=TimeSpan.FromHours(8)&&s.CatalogWork==work&&s.Provider==route.Provider&&
                s.ExactTitle==route.Title&&s.Shift==route.Episode-route.Original&&s.Numbers.Contains(route.Episode)&&
                s.Selected.Contains(route.Episode)&&s.Lines.GetValueOrDefault(route.Episode,s.Line)==route.Line&&
                (route.Source!="AniCh"||s.AniChScreened)))confirmed.Add(route.Episode);
        }
        return confirmed;
    }
    // A completed download carries stronger per-episode evidence than an
    // expired catalogue. It is never authority to retrieve another copy.
    internal bool ReceivedProgramme(string show,int subject,int season,int episode){
        try{
            if(ReadWatch(show,season,episode) is not {ProgrammeWork.Length:64,ProgrammeVotes:>=2} receipt||
               !MatchesWatch(receipt,show,season,episode,subject)||receipt.Gap.FirstSeen==default||
               receipt.Gap.FirstSeen>DateTimeOffset.UtcNow||receipt.Route.Original<=0||
               PackLine(receipt.Route.Revision) is not {} map||map.Shift!=episode-receipt.Route.Original||
               CatalogWorkKey(map.Work)!=receipt.ProgrammeWork||ReceiptLineBlocked(receipt)||
               !CanWatch(VerifiedCaption(receipt))||BangumiFor(show)!=subject||
               Shows().SingleOrDefault(x=>x.Id==show) is not {} owner||
               BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)return false;
            InitShelf();
            if(WatchSeason(owner,entry)!=season||!WatchEpisodeDue(PriorSchedule(show,subject,season),episode,
               DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime)))return false;
            var (names,year)=CandidateNames(show,season);
            if(SourceMatching.Classify(receipt.Route.Title,names,season,year)!="精确")return false;
            var file=new FileInfo(receipt.Source);
            return file.Exists&&file.Length==receipt.Size;
        }catch(Exception e)when(e is InvalidDataException or IOException or JsonException or UnauthorizedAccessException){return false;}
    }
    internal bool ProgrammeEpisodeAllowed(string show,int subject,int season,int episode,bool local=false){
        if(episode is <1 or >99999)return false;
        if(Shows().SingleOrDefault(x=>x.Id==show) is not {} row)return false;
        var now=DateTimeOffset.UtcNow;
        var vote=ProgrammeTotal(row,subject,season,now);
        if(episode>vote.Total)return local&&vote.Providers==0&&ReceivedProgramme(show,subject,season,episode);
        if(DeclaredEpisodes(subject) is not int total||episode<=total)return true;
        return ConfirmedAdditionalEpisodes(row,subject,season,total,now).Contains(episode)||
            local&&ReceivedProgramme(show,subject,season,episode);
    }

    CalendarEpisode[] PriorSchedule(string show,int subject,int? season=null){
        if(subject<=0||BangumiFor(show)!=subject)return [];
        var row=Shows().SingleOrDefault(r=>r.Id==show);
        if(row==null)return [];
        try{
            var proof=Proof(show);
            if(proof is not {Air.Length:>0}||proof.At>DateTimeOffset.UtcNow||
               proof.Subject!=subject||proof.Title!=row.Site)return [];
            if(season==null){
                InitShelf();
                season=Ordinal(row,BangumiEntries().SingleOrDefault(e=>e.Id==subject));
            }
            return season>0&&proof.Season==season?proof.Air:[];
        }catch(JsonException){return [];}
    }

    static IEnumerable<SourceCheck> RecentCatalogs(TrackProof proof,DateTimeOffset now){
        if(proof.At>now||now-proof.At>TimeSpan.FromHours(8))yield break;
        foreach(var check in (proof.Sites??[]).Concat(proof.Recent??[])){
            if(check is not {Selected.Length:>0,ExactTitle.Length:>0})continue;
            var at=check.ObservedAt??proof.At;
            if(at<=now&&now-at<=TimeSpan.FromHours(8))yield return check with{ObservedAt=at};
        }
    }
    // Both pages already obtained the binding, season, and proof from one
    // read transaction. Reuse those exact records instead of querying the
    // entire calendar again for every show. Never cache them across reads.
    readonly record struct ProgressTables(bool Catalog,bool Totals,bool Proof);
    ProgressTables ReadProgressTables(){
        bool catalog=MigrationTable("source_page")||MigrationTable("source_list")||MigrationTable("source_pin")||
            MigrationTable("mikan_observation")||MigrationTable("animeko_observation");
        // Only existing, partially migrated catalogues need the compatibility path.
        if(catalog)InitShelf();
        return new(catalog,MigrationTable("bangumi_episode_meta"),MigrationTable("tracking_proof"));
    }
    EpisodeCoverage ReadBoundProgress(ProgressTables tables,ShowRow row,int season,int subject,TrackProof? proof,
        DateTimeOffset now,List<(int Episode,string Provider)>? sources=null){
        if(!row.Tracking||season<=0||subject<=0)return new([],[],null);
        int? declared=tables.Totals?DeclaredEpisodes(subject):null;
        if(!tables.Catalog){
            if(proof!=null&&(proof.Title!=row.Site||proof.Subject!=subject||proof.Season!=season||proof.At>now))proof=null;
            var window=new EpisodeWindow(proof?.Air??[],DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime),declared);
            return new(window.Aired,[],declared);
        }
        return EpisodeProgress(row,season,subject,proof,now,sources,VoteForProgramme(row,subject,season,now,declared,proof));
    }
    EpisodeCoverage EpisodeProgress(ShowRow row,int season,int subject,TrackProof? proof,DateTimeOffset now,
        List<(int Episode,string Provider)>? sources=null,EpisodeConsensus? boundVote=null){
        if(!row.Tracking||season<=0||subject<=0)return new([],[],null);
        var vote=boundVote??ProgrammeTotal(row,subject,season,now);
        int? declared=vote.Total;
        if(proof!=null&&(proof.Title!=row.Site||proof.Subject!=subject||proof.Season!=season||proof.At>now))proof=null;
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var window=new EpisodeWindow(proof?.Air??[],today,declared);
        int[] mikan=ReadMikanCatalog(row,season,subject,now).Where(window.Allows).Distinct().Order().ToArray();
        var animeko=AnimekoObservations(row,season,subject,now).Where(x=>x.Episodes.Length>0)
            .Select(x=>x with{Episodes=x.Episodes.Where(window.Allows).ToArray()}).Where(x=>x.Episodes.Length>0).ToArray();
        var supplied=animeko.Length==0?mikan:mikan.Concat(animeko.SelectMany(x=>x.Episodes)).Distinct().Order().ToArray();
        var recent=proof==null?[]:RecentCatalogs(proof,now).ToArray();
        if(proof==null||recent.Length==0)return new(window.Aired,supplied,declared){Mikan=mikan,Animeko=animeko,TotalEstimated=vote.Estimated};
        var display=proof with{Sites=recent};
        // Catalogue observations and permission to receive media are independent.
        // Recheck active providers, season, current binding, pin, caption line and
        // mapped episode. Raw numbers may include trailers and discarded lines.
        // The episode table needs provider names for the *same* validated
        // observations. Do not reconstruct these later from raw site numbers.
        int Observe(int episode,string provider){
            sources?.Add((episode,provider));
            return episode;
        }
        var checkedCatalogs=recent.Where(s=>s is {CatalogSource.Length:>0})
            .SelectMany(s=>CatalogEpisodes(row,season,s,now).Where(window.Allows).Select(ep=>Observe(ep,s.Provider)));
        if(recent.All(s=>s.CatalogSource!=""))
            return new(window.Aired,checkedCatalogs.Concat(supplied).Distinct().Order().ToArray(),declared){Mikan=mikan,Animeko=animeko,TotalEstimated=vote.Estimated};
        var exact=SourceCandidates(row.Id,season).Where(h=>h.Bound&&h.Verdict=="精确")
            .Select(h=>(h.Source,h.Title)).ToHashSet();
        var observed=SourceOptions(row.Id,season)
            .Where(r=>window.Allows(r.Episode)&&exact.Contains((r.Source,r.Title))&&
                !PlaybackLineBlocklist.Listed(r.Source,r.Line)&&!EditionTags.Classify(r.Title,r.Line).Extra&&
                ProofHasRoute(display,r))
            .Select(r=>Observe(r.Episode,r.Provider)).Concat(checkedCatalogs).Concat(supplied).Distinct().Order().ToArray();
        return new(window.Aired,observed,declared){Mikan=mikan,Animeko=animeko,TotalEstimated=vote.Estimated};
    }
}
