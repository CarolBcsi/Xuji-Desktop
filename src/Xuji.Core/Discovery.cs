using System.Text.Json;
using System.Text.RegularExpressions;
namespace Xuji.Core;

public sealed record SiteDetail(string Id,string Title,int Season,string Region,int Weekday,string Status,
    int[] Episodes,int[] Local,int[] Rendered,int[] Published,int[] Review);
public sealed record SiteScan(string Site,string Lane,DateTimeOffset Captured,int[] Days,SiteDetail[] Entries,
    string? BlockReason=null,DateTimeOffset? RetryAt=null);
public sealed record ScanReport(int Total,int Valid,int Failed,int Skipped,int Unchecked,string Summary);
public sealed record DiscoveryEpisode(string Site,string Id,int Season,int Episode,string Kind,DateTimeOffset FirstSeen);
public sealed record DiscoveryRow(string Site,string Id,int Season,string Title,string Region,string Status,
    DateTimeOffset? LastGood,string Source,string Local,string Rendered,string Published,string Review,
    string Gaps,string Tail,bool Bound,int Eligible){
    public string Checked=>LastGood?.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm:ss")??"—";
}
public sealed partial class Store {
    void InitDiscovery()=>Exec("""
        CREATE TABLE IF NOT EXISTS discovery(
          site TEXT NOT NULL,id TEXT NOT NULL,season INTEGER NOT NULL,seen INTEGER NOT NULL,
          observed TEXT NOT NULL,status TEXT NOT NULL,trusted TEXT,good_at INTEGER,bound INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY(site,id,season));
        CREATE UNIQUE INDEX IF NOT EXISTS one_catalog_binding ON discovery(id) WHERE bound=1;
        CREATE TABLE IF NOT EXISTS discovery_gap(
          site TEXT NOT NULL,id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,kind TEXT NOT NULL,
          first_seen INTEGER NOT NULL,PRIMARY KEY(site,id,season,episode));
        CREATE TABLE IF NOT EXISTS discovery_main(site TEXT PRIMARY KEY,stamp INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS discovery_site(
          site TEXT PRIMARY KEY,stamp INTEGER NOT NULL,reason TEXT NOT NULL,retry INTEGER NOT NULL);
        """);
    internal static bool ValidEpisodes(SiteDetail d){
        static bool Valid(int[]? items)=>items!=null&&items.Length<=99999&&items.All(e=>e is >=1 and <=99999)
            &&items.Length==items.Distinct().Count();
        return Valid(d.Episodes)&&d.Episodes.Length>0&&Valid(d.Local)&&Valid(d.Rendered)&&Valid(d.Published)
            &&Valid(d.Review)&&!d.Published.Intersect(d.Review).Any();
    }
    static int Weekday(DateTimeOffset time)=>((int)time.ToOffset(TimeSpan.FromHours(8)).DayOfWeek+6)%7+1;
    static bool StableId(string? id)=>Regex.IsMatch(id??"",@"\A[A-Za-z0-9]{1,64}\z");
    public ScanReport RecordScan(SiteScan scan,DateTimeOffset now,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        return Atomic(()=>RecordScanInside(scan,now,token));
    }
    ScanReport RecordScanInside(SiteScan scan,DateTimeOffset now,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!StableId(scan.Site)||scan.Lane is not ("main" or "today")||scan.Entries==null||
           scan.Entries.Length>10000||scan.Days==null||scan.Captured>now||scan.Captured==default)
            throw new InvalidDataException("来源、通道、时间或记录数异常");
        if(scan.BlockReason is not (null or "login" or "verify" or "limited" or "denied")||
           scan.BlockReason!=null&&(scan.RetryAt==null||scan.RetryAt<=scan.Captured))
            throw new InvalidDataException("暂停原因或复核时间无效");
        if(scan.Entries.Any(d=>d==null||!StableId(d.Id)||d.Season is <1 or >9999||d.Weekday is <1 or >7||
            d.Status is not ("ok" or "failed" or "skipped" or "unchecked")||string.IsNullOrWhiteSpace(d.Title)||
            d.Title.Length>180||d.Title.Any(char.IsControl)||d.Region==null||d.Region.Length>40))
            throw new InvalidDataException("发现条目缺少明确身份或状态");
        var today=Weekday(scan.Captured);
        if(scan.Lane=="today"&&(!scan.Days.SequenceEqual([today])||scan.Entries.Any(x=>x.Weekday!=today)))
            throw new InvalidDataException("快线只能包含采集当日的条目");
        bool coverage=scan.Lane=="today"||scan.Days.Order().SequenceEqual(Enumerable.Range(1,7));
        var groups=scan.Entries.GroupBy(x=>(x.Id,x.Season)).ToArray();
        var splitSeasons=groups.GroupBy(g=>g.Key.Id).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var sharedNames=groups.GroupBy(g=>TitleKey(g.First().Title)).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        InitDiscovery();
        var stamp=scan.Captured.ToUnixTimeMilliseconds();
        string reason="";long retry=0,last=-1;
        using(var c=Cmd("SELECT stamp,reason,retry FROM discovery_site WHERE site=$0",scan.Site))
        using(var r=c.ExecuteReader())if(r.Read()){last=r.GetInt64(0);reason=r.GetString(1);retry=r.GetInt64(2);}
        using var priorMain=Cmd("SELECT stamp FROM discovery_main WHERE site=$0",scan.Site);
        if(priorMain.ExecuteScalar() is long mainTime&&stamp<mainTime)return IgnoredRound(scan,now,groups.Length,"较早快照");
        if(now-scan.Captured>TimeSpan.FromMinutes(45))
            return IgnoredRound(scan,now,groups.Length,"证据过期");
        int detailFailures=0,conflicts=0;
        var valid=0;var failed=0;var skipped=0;var uncheckedCount=0;
        if(stamp>=last&&scan.BlockReason!=null){
            reason=scan.BlockReason;retry=Math.Max(retry,scan.RetryAt!.Value.ToUnixTimeMilliseconds());
        }else if(stamp>=last&&stamp>=retry&&coverage&&scan.Entries.Length>0&&scan.Entries.All(d=>d.Status=="ok"&&ValidEpisodes(d))
            &&groups.All(g=>g.Select(x=>JsonSerializer.Serialize(x)).Distinct().Count()==1)){
            reason="";retry=0;
        }
        Exec("INSERT OR REPLACE INTO discovery_site VALUES($0,$1,$2,$3)",scan.Site,Math.Max(stamp,last),reason,retry);
        if(scan.Lane=="main"){
            Exec("INSERT OR REPLACE INTO discovery_main VALUES($0,$1)",scan.Site,stamp);
            Exec("UPDATE discovery SET status='本轮未检查' WHERE site=$0 AND (seen<$1 OR (seen=$1 AND status='可信'))",scan.Site,stamp);
        }
        foreach(var group in groups){
            token.ThrowIfCancellationRequested();
            var d=group.First();var raw=JsonSerializer.Serialize(d);
            bool conflict=group.Any(x=>JsonSerializer.Serialize(x)!=raw);
            using(var existing=Cmd("SELECT seen,observed,status FROM discovery WHERE site=$0 AND id=$1 AND season=$2",scan.Site,d.Id,d.Season))
            using(var old=existing.ExecuteReader())if(old.Read()){
                if(old.GetInt64(0)>stamp){uncheckedCount++;continue;}
                if(old.GetInt64(0)==stamp&&(old.GetString(1)!=raw||old.GetString(2)=="元数据冲突"))conflict=true;
            }
            string status=conflict?"元数据冲突":
                d.Status switch{"skipped"=>"熔断跳过","failed"=>"详情失败","unchecked"=>"未检查",
                _ when !coverage=>"周表不全",_ when reason!=""=>"站点暂停",
                _ when !ValidEpisodes(d)=>"集号证据无效",_=>"可信"};
            if(status=="可信"){
                ObserveTitle(scan.Site,d,scan.Captured,now,splitSeasons.Contains(d.Id)||sharedNames.Contains(TitleKey(d.Title)));
                valid++;
            }
            else if(status=="熔断跳过")skipped++;
            else if(status=="未检查")uncheckedCount++;
            else {
                if(status=="详情失败")detailFailures++;
                if(status=="元数据冲突")conflicts++;
                failed++;
            }
            Exec("""
              INSERT INTO discovery(site,id,season,seen,observed,status) VALUES($0,$1,$2,$3,$4,$5)
              ON CONFLICT(site,id,season) DO UPDATE SET seen=excluded.seen,observed=excluded.observed,status=excluded.status
              """,scan.Site,d.Id,d.Season,stamp,raw,status);
            if(status!="可信")continue;
            Exec("UPDATE discovery SET trusted=observed,good_at=seen WHERE site=$0 AND id=$1 AND season=$2",scan.Site,d.Id,d.Season);
            var available=d.Local.Concat(d.Rendered).Concat(d.Published).Concat(d.Review).ToHashSet();
            var high=available.DefaultIfEmpty().Max();
            var missing=d.Episodes.Except(available).ToHashSet();
            using(var query=Cmd("SELECT episode FROM discovery_gap WHERE site=$0 AND id=$1 AND season=$2",scan.Site,d.Id,d.Season)){
                var closed=new List<int>();
                using(var r=query.ExecuteReader())while(r.Read())if(!missing.Contains(r.GetInt32(0)))closed.Add(r.GetInt32(0));
                foreach(int ep in closed)Exec("DELETE FROM discovery_gap WHERE site=$0 AND id=$1 AND season=$2 AND episode=$3",scan.Site,d.Id,d.Season,ep);
            }
            foreach(int ep in missing)Exec("""
                INSERT INTO discovery_gap VALUES($0,$1,$2,$3,$4,$5)
                ON CONFLICT(site,id,season,episode) DO UPDATE SET kind=excluded.kind
                """,scan.Site,d.Id,d.Season,ep,ep>high?"新增":"缺口",stamp);
        }
        return FinishRound(scan,now,groups.Select(g=>g.First()).ToArray(),valid,failed,skipped,uncheckedCount,
            detailFailures,conflicts,reason==""?"":DescribeHold(reason,retry),token);
    }
    static string DescribeHold(string reason,long retry){
        var why=reason switch{"login"=>"需登录","verify"=>"需人工验证","limited"=>"站点限速",_=>"站点拒绝"};
        return why+"，复核不早于 "+DateTimeOffset.FromUnixTimeMilliseconds(retry).ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
    }
    List<DiscoveryEpisode> ReadGaps(){
        var list=new List<DiscoveryEpisode>();
        using var c=Cmd("SELECT * FROM discovery_gap ORDER BY site,id,season,episode");
        using var r=c.ExecuteReader();
        while(r.Read())list.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetString(4),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5))));
        return list;
    }
    static string CountHigh(int[]? values)=>values==null?"—":values.Length+" / "+values.DefaultIfEmpty().Max();
    HashSet<(string,int,int)> IneligibleEpisodes(){
        var blocked=ReviewBlocks().Select(x=>(x.Show,x.Season,x.Episode)).ToHashSet();
        blocked.UnionWith(IntakeSubmissionGuards().Where(x=>x.State is "accepted" or "intent" or "unknown")
            .Select(x=>(x.Show,x.Season,x.Episode)));
        var history=MigrationHistory().Where(x=>x.State=="待核实").ToLookup(x=>x.ShowId);
        if(history.Count!=0){
            foreach(var gap in ReadGaps())
                if(history[gap.Id].Concat(history[""]).Any(h=>PossiblySame(h,gap.Id,gap.Episode)))
                    blocked.Add((gap.Id,gap.Season,gap.Episode));
        }
        if(MigrationTable("sample_delivery")){
            using var q=Cmd("SELECT show_id,season,episode FROM sample_delivery");
            using var r=q.ExecuteReader();
            while(r.Read())blocked.Add((r.GetString(0),r.GetInt32(1),r.GetInt32(2)));
        }
        return blocked;
    }
    public List<DiscoveryRow> Discoveries(DateTimeOffset now,bool uploading=false){
        InitDiscovery();
        var gaps=ReadGaps().ToLookup(x=>(x.Site,x.Id,x.Season));
        var shows=Shows().ToDictionary(x=>x.Id);
        var scopes=Pauses().Where(x=>x.Paused).ToArray();
        var running=Control().Intent=="simulation"&&!scopes.Any(p=>p.Scope==(uploading?"upload":"preparation"));
        var intakes=Intakes();
        var ready=intakes.Where(x=>x.State=="ready").ToLookup(x=>(x.Site,x.Show,x.Season));
        var complete=intakes.Any(x=>x.State=="ready")?RenderJobs().Where(x=>x.State=="completed").Select(x=>x.Id).ToHashSet():[];
        var assigned=intakes.Select(x=>(x.Site,x.Show,x.Season,x.Episode)).ToHashSet();
        var flags=LibraryFlags();
        var blocks=IneligibleEpisodes();
        var rows=new List<DiscoveryRow>();
        var subscribed=SubscribedEpisodes();
        using var c=Cmd("""
          SELECT d.site,d.observed,d.trusted,d.good_at,d.status,d.bound,s.reason,s.retry
          FROM discovery d JOIN discovery_site s ON s.site=d.site
          """);
        using var r=c.ExecuteReader();
        while(r.Read()){
            var site=r.GetString(0);var d=JsonSerializer.Deserialize<SiteDetail>(r.GetString(1))!;
            var good=r.IsDBNull(2)?null:JsonSerializer.Deserialize<SiteDetail>(r.GetString(2));
            DateTimeOffset? at=r.IsDBNull(3)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3));
            var bound=r.GetBoolean(5);
            var status=r.GetString(4);
            var linked=shows.GetValueOrDefault(d.Id);
            if(r.GetString(6)!="")status=DescribeHold(r.GetString(6),r.GetInt64(7));
            else if(status=="可信"){
                if(at==null||at>now||now-at>TimeSpan.FromMinutes(45))status="证据过期";
                else if(d.Region!="日本")status=string.IsNullOrWhiteSpace(d.Region)?"地区未知":"非目标地区";
                else if(blocks.Contains((d.Id,0,0)))status="审核剔除";
                else if(!bound)status="待核准";
                else if(linked==null||flags.GetValueOrDefault(d.Id).Removed)status="已移出";
                else if(linked.Site!=d.Title)status="站名变更待核";
                else if(!linked.Tracking||!linked.Download)status="未授权下载";
                else if(!running||scopes.Any(p=>p.Scope=="show"&&p.Key==d.Id))status="暂停或停止";
            }
            var done=ready[(site,d.Id,d.Season)];
            var received=done.Select(x=>x.Episode).ToHashSet();
            var local=good?.Local.Union(received).ToArray();
            var rendered=good?.Rendered.Union(done.Where(x=>complete.Contains(x.RenderId)).Select(x=>x.Episode)).ToArray();
            var items=gaps[(site,d.Id,d.Season)].Where(x=>!received.Contains(x.Episode));
            string Text(string kind)=>string.Join(",",items.Where(x=>x.Kind==kind).Select(x=>x.Episode));
            rows.Add(new(site,d.Id,d.Season,d.Title,d.Region,status,at,CountHigh(good?.Episodes),CountHigh(local),
                CountHigh(rendered),CountHigh(good?.Published),CountHigh(good?.Review),Text("缺口"),Text("新增"),bound,
                status=="可信"?items.Count(x=>subscribed(d.Id,d.Season,x.Episode)&&!blocks.Contains((d.Id,d.Season,x.Episode))&&!assigned.Contains((site,d.Id,d.Season,x.Episode))):0));
        }
        return rows.OrderByDescending(x=>x.Region=="日本").ThenBy(x=>x.Title).ThenBy(x=>x.Season).ToList();
    }
    public List<DiscoveryEpisode> DiscoveryQueue(DateTimeOffset now){
        InitDiscovery();
        return Atomic(()=>CurrentGaps(now));
    }
    List<DiscoveryEpisode> CurrentGaps(DateTimeOffset now){
            if(!Dispatch().Receive)return new List<DiscoveryEpisode>();
            var eligible=Discoveries(now).Where(x=>x.Eligible>0).Select(x=>(x.Site,x.Id,x.Season)).ToHashSet();
            var occupied=Intakes().Select(x=>(x.Site,x.Show,x.Season,x.Episode)).ToHashSet();
            var blocks=IneligibleEpisodes();
            var subscribed=SubscribedEpisodes();
            return ReadGaps().Where(x=>subscribed(x.Id,x.Season,x.Episode)&&!blocks.Contains((x.Id,x.Season,x.Episode))&&eligible.Contains((x.Site,x.Id,x.Season))&&!occupied.Contains((x.Site,x.Id,x.Season,x.Episode))).ToList();
    }
    public void ConfirmDiscovery(string site,string id,int season,DateTimeOffset now,DiscoveryRow? preview=null){
        InitDiscovery();Atomic(()=>{
            var row=Discoveries(now).Single(x=>x.Site==site&&x.Id==id&&x.Season==season);
            if(preview!=null&&preview!=row)throw new InvalidOperationException("记录已变化，请刷新后重新选择");
            if(row.Status!="待核准")throw new InvalidOperationException("仅允许核准新鲜、完整的日本地区条目");
            using var linked=Cmd("SELECT 1 FROM discovery WHERE id=$0 AND bound=1",id);
            if(linked.ExecuteScalar()!=null)throw new InvalidOperationException("同一ID已绑定不同站点或季度，请人工核对");
            var prior=Shows().SingleOrDefault(x=>x.Id==id);
            if(prior!=null&&(prior.Site!=row.Title||IsShowRemoved(id)))throw new InvalidOperationException("现有名单身份冲突或已移出");
            if(prior==null)Exec("INSERT INTO shows VALUES($0,$1,$1,0,0,0,'{}','')",id,row.Title);
            Exec("UPDATE discovery SET bound=1 WHERE site=$0 AND id=$1 AND season=$2",site,id,season);
            Event("DISCOVERY_LINKED",site+" "+id+" S"+season);return true;
        });
    }
}

