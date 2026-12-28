namespace Xuji.Core;

public sealed partial class Store {
    // Upgrade existing mappings once per discrepancy. Queue behind already
    // due titles and keep request backoff, site pauses and source pins intact.
    internal bool ScheduleProgrammeCheck(ShowRow owner,OnlineWatchStatus state,DateTimeOffset now){
        if(!owner.Download||!owner.Tracking||owner.Id!=state.Show||state.Season<=0||state.Failures!=0||
           state.Due<=now.AddMinutes(3)||BangumiFor(owner.Id)!=state.Subject||
           DeclaredEpisodes(state.Subject) is not int total||!WatchAllowed(owner,state.Subject,state.Season))return false;
        var routes=SourceOptions(owner.Id,state.Season).Where(r=>r.Episode>total&&r.Original>0&&!r.Attachment&&
            WatchSupported(r.Source)&&SourceDownloadAllowed(r.Source)&&!EditionTags.Classify(r.Title,r.Line).Extra).ToArray();
        if(routes.Length==0)return false;
        var exact=SourceCandidates(owner.Id,state.Season).Where(h=>h.Bound&&h.Verdict=="精确").Select(h=>h.Source).ToHashSet();
        var paused=OnlineWatchHolds();
        var highest=routes.Where(r=>exact.Contains(r.Source)&&!WatchHostPaused(paused,WatchHost(r)))
            .Select(r=>r.Episode).DefaultIfEmpty().Max();
        if(highest==0||ProgrammeTotal(owner,state.Subject,state.Season,now).Providers>0||
           ReceivedProgramme(owner.Id,state.Subject,state.Season,highest))return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS watch_programme_check(
                show TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,total INTEGER NOT NULL,
                episode INTEGER NOT NULL,PRIMARY KEY(show,subject,season,total,episode))
            """);
        return Atomic(()=>{
            using var claim=Cmd("INSERT OR IGNORE INTO watch_programme_check VALUES($0,$1,$2,$3,$4)",
                owner.Id,state.Subject,state.Season,total,highest);
            if(claim.ExecuteNonQuery()!=1)return false;
            WatchSave(state with{Due=now,Status="来源更新高于登记集数，等待核实正片"});
            return true;
        });
    }

    // Bound sources and explicit single-site choices have their own refresh
    // policy. Spread first-time work searches across shows instead of letting
    // one unbound title monopolise the calendar loop for 20+ network requests.
    internal HashSet<string> ScheduleDiscoveries(ShowRow show,int subject,int season,IEnumerable<string> candidates,
        Action<int>? pending,DateTimeOffset? at=null){
        var now=at??DateTimeOffset.UtcNow;
        var recent=new Dictionary<string,long>(StringComparer.Ordinal);
        Exec("""
            CREATE TABLE IF NOT EXISTS watch_discovery(
                show TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,provider TEXT NOT NULL,
                title TEXT NOT NULL,visited INTEGER NOT NULL,PRIMARY KEY(show,subject,season,provider))
            """);
        using(var q=Cmd("SELECT provider,visited FROM watch_discovery WHERE show=$0 AND subject=$1 AND season=$2 AND title=$3",
            show.Id,subject,season,show.Site))
        using(var rows=q.ExecuteReader())while(rows.Read())recent[rows.GetString(0)]=rows.GetInt64(1);
        var due=candidates.Distinct(StringComparer.Ordinal)
            .Where(x=>!recent.TryGetValue(x,out var last)||last<=now.AddHours(-4).UtcTicks||last>now.UtcTicks)
            // If a show is checked less often than the cooldown, the first
            // four sites are always due too. Rotate the oldest checks first.
            .OrderBy(x=>recent.ContainsKey(x)?1:0)
            .ThenBy(x=>recent.GetValueOrDefault(x)).ToArray();
        const int batch=4;
        pending?.Invoke(Math.Max(0,due.Length-batch));
        return due.Take(batch).ToHashSet(StringComparer.Ordinal);
    }
    // Only discovery jobs in the expanded pool may stage an unlabelled
    // candidate. This never qualifies a file for receipt, render or upload.
    internal bool MayInspectUnknown(string source,EditionMark mark){
        if(mark is not {Language:"未知",Extra:false}||source==PublicIndexSource||!WatchSupported(source)||
           !SourcePoolActive()||!MigrationTable("source_pool_member"))return false;
        using var q=Cmd("SELECT 1 FROM source_pool_member WHERE provider=$0",source);
        return q.ExecuteScalar()!=null;
    }
    bool CanStageLine(string source,EditionMark mark)=>CanWatch(mark)||MayInspectUnknown(source,mark);
    internal static int InspectionRank(EditionMark mark)=>EditionRule.HasHans(mark)&&!mark.Extra?0:
        mark is {Language:"未知",Extra:false}?1:CanWatch(mark)?2:3;

    // Unknown and traditional are not equivalent. While the first pass still
    // has untried authorized catalogs, leave the traditional file as a fallback.
    internal int PendingSimplifiedSearch(ShowRow owner,int subject,int season){
        if(!SourcePoolActive()||PinnedSource(owner.Id,season)!=""||!MigrationTable("watch_discovery"))return 0;
        var tried=SourceCandidates(owner.Id,season).Where(h=>h.Bound).Select(h=>h.Source).ToHashSet();
        using(var q=Cmd("SELECT provider FROM watch_discovery WHERE show=$0 AND subject=$1 AND season=$2 AND title=$3",
            owner.Id,subject,season,owner.Site))
        using(var r=q.ExecuteReader())while(r.Read())tried.Add(r.GetString(0));
        var paused=OnlineWatchHolds();
        var feeds=FeedPauses().Select(h=>h.Source).ToHashSet();
        var active=SeasonProviders(owner.Id,season).Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)).ToArray();
        // BindWatchSources runs all authorized providers in a single pass
        // without a discovery journal when there are four or fewer left.
        if(active.Length<=4)return 0;
        return active.Count(p=>
            p.Id!="AniCh"&&!tried.Contains(p.Id)&&!feeds.Contains(p.Id)&&
            (WatchCatalogHost(p) is not {} host||!WatchHostPaused(paused,host)));
    }
    // Only an otherwise usable traditional fallback starts this wait. Discovery
    // rotation, process restarts and previews must not reset the episode clock.
    internal const int CaptionWaitMinutes=30;
    internal bool AwaitSimplified(ShowRow owner,int subject,int season,int episode,DateTimeOffset now,bool begin){
        if(!MigrationTable("watch_caption_wait")){
            if(!begin)return true;
            Exec("""
                CREATE TABLE IF NOT EXISTS watch_caption_wait(
                    show TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
                    title TEXT NOT NULL,started INTEGER NOT NULL,PRIMARY KEY(show,subject,season,episode));
                """);
        }
        using var query=Cmd("""
            SELECT started FROM watch_caption_wait
            WHERE show=$0 AND subject=$1 AND season=$2 AND episode=$3 AND title=$4
            """,owner.Id,subject,season,episode,owner.Site);
        if(query.ExecuteScalar() is long start&&start>0&&start<=now.UtcTicks)
            return now.UtcTicks-start<TimeSpan.FromMinutes(CaptionWaitMinutes).Ticks;
        if(begin)Exec("INSERT OR REPLACE INTO watch_caption_wait VALUES($0,$1,$2,$3,$4,$5)",
            owner.Id,subject,season,episode,owner.Site,now.UtcTicks);
        return true;
    }
    internal void RememberDiscovery(ShowRow show,int subject,int season,string provider,DateTimeOffset? at=null)=>
        Exec("INSERT OR REPLACE INTO watch_discovery VALUES($0,$1,$2,$3,$4,$5)",
            show.Id,subject,season,provider,show.Site,(at??DateTimeOffset.UtcNow).UtcTicks);
}
