namespace Xuji.Core;

public sealed partial class Store {
    // Scheduling hint only. Neither a file name nor an old catalogue is a
    // receipt. WatchPlan must still validate the current route and air date.
    internal static int MappedLibraryGap(ShowRow owner,int subject,int season,int[] local,
        TrackProof proof,int? total,DateTimeOffset now,Func<int,bool> available){
        if(!owner.Tracking||!owner.Upload||!owner.Download||local.Length==0||proof.Title!=owner.Site||
           proof.Subject!=subject||proof.Season!=season||proof.At>now||subject<=0||season<=0)return 0;
        var window=new EpisodeWindow(proof.Air,DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime),total);
        var files=local.ToHashSet();
        return proof.Sites.Where(s=>s is {CatalogSource:"",ExactTitle.Length:>0,Provider.Length:>0,Selected.Length:>0})
            .SelectMany(s=>s.Selected.Where(n=>window.Allows(n)&&!files.Contains(n)&&
                (files.Contains(n-1)||files.Contains(n+1))).Select(n=>(n,s.Provider)))
            .Distinct().GroupBy(x=>x.n).Where(g=>g.Count()>=2).Select(g=>g.Key).OrderDescending()
            .FirstOrDefault(available);
    }

    // Offer at most one accelerated fresh turn between ordinary fresh turns.
    // A second, independent turn handles due scans for expired mappings. Do
    // not advance the ordinary cursor or change the oldest-retry selection.
    bool GapTurnAvailable(int lane){
        using var q=Cmd("SELECT ordinary FROM watch_gap_turn WHERE lane=$0",lane);
        return q.ExecuteScalar() is not 1L;
    }
    void RecordGapTurn(int lane,bool accelerated)=>
        Exec("INSERT OR REPLACE INTO watch_gap_turn VALUES($0,$1)",lane,accelerated?1:0);
    void InitGapTurns()=>Exec("""
        CREATE TABLE IF NOT EXISTS watch_gap_turn(lane INTEGER PRIMARY KEY,ordinary INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS watch_gap_scan(
            show TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,checked INTEGER NOT NULL,
            PRIMARY KEY(show,subject,season));
        """);

    internal OnlineWatchStatus? DueGapScan(IEnumerable<OnlineWatchStatus> due,DateTimeOffset now){
        InitGapTurns();
        if(!GapTurnAvailable(2))return null;
        var marked=new HashSet<(string,int,int)>();
        using(var q=Cmd("SELECT show,subject,season FROM watch_gap_scan WHERE checked BETWEEN $0 AND $1",
                  now.AddMinutes(-30).UtcTicks,now.UtcTicks))
        using(var rows=q.ExecuteReader())while(rows.Read())marked.Add((rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2)));
        return due.FirstOrDefault(s=>s.Due<=now&&marked.Contains((s.Show,s.Subject,s.Season)));
    }

    internal void ReserveGapScan(OnlineWatchStatus current,DateTimeOffset now,bool accelerated){
        Atomic(()=>{
            WatchSave(current with{Due=now.AddMinutes(10),Status="查询中或上次中断，限频等待"});
            RecordGapTurn(2,accelerated);
            Exec("DELETE FROM watch_gap_scan WHERE show=$0 AND subject=$1 AND season=$2",
                current.Show,current.Subject,current.Season);
            return true;
        });
    }

    Dictionary<string,int> FindWatchGaps(ShowRow[] owners,Dictionary<string,int[]>? local,
        HashSet<(string,int,int)> cooling,HashSet<(string,int,int)> retries,DateTimeOffset now,CancellationToken ct){
        var gaps=new Dictionary<string,int>(StringComparer.Ordinal);
        if(local==null)return gaps;
        var subjects=BoundSubjects();
        var held=OnlineWatchHolds();
        var providers=SourceProviders().Where(p=>DownloadRestriction(p,held)=="")
            .ToDictionary(p=>p.Id,CatalogIdentity,StringComparer.Ordinal);
        foreach(var owner in owners){
            ct.ThrowIfCancellationRequested();
            if(!owner.Tracking||!owner.Upload||!owner.Download||!local.TryGetValue(owner.Id,out var files)||
               files.Length==0||!subjects.TryGetValue(owner.Id,out var subject))continue;
            try{
                if(Proof(owner.Id) is not {} proof||proof.Season<=0||proof.Subject!=subject||proof.Title!=owner.Site)continue;
                int season=proof.Season;
                bool stale=now-proof.At>TimeSpan.FromHours(8);
                // A higher outlier or a changed line must not hide the next
                // eligible gap. Initialise the per-season evidence only after
                // finding a plausible gap, and reuse it for the other candidates.
                int? total=null;
                bool? allowed=null;
                ILookup<int,SourceRoute>? routes=null;
                bool Eligible(int ep){
                    ct.ThrowIfCancellationRequested();
                    var key=(owner.Id,season,ep);
                    if(cooling.Contains(key)||!stale&&retries.Contains(key))return false;
                    if((allowed??=WatchAllowed(owner,subject,season))==false||
                       ReadVerifiedPublished(owner.Id,season,ep)||IsReviewBlocked(owner.Id,season,ep)||
                       ReadRepair(owner.Id,season,ep) is {Ready:false}||!ReceptionRule(owner.Id,season).Includes(ep))return false;
                    if(routes==null){
                        total=ProgrammeTotal(owner,subject,season,now).Total;
                        // Manual candidates can include ambiguous bindings. An
                        // accelerated turn needs two currently usable, exact sites.
                        routes=ApplyEdition(RawSourceOptions(owner.Id,season,exactOnly:true),
                            CurrentEdition(owner.Id,season)).ToLookup(r=>r.Episode);
                    }
                    if(ep>total)return false;
                    return routes[ep].Where(r=>r.Original>0&&!r.Attachment&&providers.ContainsKey(r.Source)&&
                            !WatchHostPaused(held,WatchHost(r))&&ProofHasRoute(proof,r)&&CanStageLine(r.Source,PlaybackMark(r)))
                        .Select(r=>providers[r.Source]).Distinct().Take(2).Count()==2;
                }
                int episode=MappedLibraryGap(owner,subject,season,files,proof,null,now,Eligible);
                if(episode==0)continue;
                if(stale){
                    Exec("""
                        INSERT OR REPLACE INTO watch_gap_scan(show,subject,season,checked) VALUES($0,$1,$2,$3)
                        """,owner.Id,subject,season,now.UtcTicks);
                }else gaps.Add(owner.Id,episode);
            }catch(Exception e)when(WatchFailure(e)||e is System.Text.Json.JsonException){
                ct.ThrowIfCancellationRequested();
            }
        }
        return gaps;
    }
}
