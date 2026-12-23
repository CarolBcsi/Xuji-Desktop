using System.Text.Json;
namespace Xuji.Core;

public sealed record ShelfRepair(ShelfHealth Row,int[] Episodes,int[] Added,string Stamp,long Generation);
public sealed partial class Store {
    // One checkpoint per schedule. History is evidence only, never a route or a new permission.
    string HealthOrigin(ShelfSchedule plan)=>SweepHash(new{
        database=Path.GetFullPath(db.DataSource).ToUpperInvariant(),
        plan.Id,plan.Hit,plan.Generation,plan.File,plan.Line,plan.Offset,plan.Weekday
    });
    void HealthCheckpoint(long id,string result,DateTimeOffset now,int[]? episodes,int[] added,ShelfSchedule? failed=null){
        Exec("""
            CREATE TABLE IF NOT EXISTS shelf_health(
                plan INTEGER PRIMARY KEY REFERENCES shelf_schedule(id),result TEXT NOT NULL,
                checked_at INTEGER,trusted INTEGER,episodes TEXT NOT NULL,added TEXT NOT NULL,revision TEXT NOT NULL);
            """);
        long ms=now.ToUnixTimeMilliseconds();
        Exec("""
            INSERT INTO shelf_health(plan,result,checked_at,trusted,episodes,added,revision)
            VALUES($0,$1,CASE WHEN $1='未检查' THEN NULL ELSE $2 END,
                CASE WHEN $1='待复核' THEN NULL ELSE $2 END,$3,$4,$5)
            ON CONFLICT(plan) DO UPDATE SET result=excluded.result,checked_at=excluded.checked_at,
                trusted=coalesce(excluded.trusted,shelf_health.trusted),
                episodes=CASE WHEN excluded.trusted IS NULL THEN shelf_health.episodes ELSE excluded.episodes END,
                added=excluded.added,revision=excluded.revision
            """,id,result,ms,JsonSerializer.Serialize(episodes??[]),JsonSerializer.Serialize(added),failed==null?Guid.NewGuid().ToString("N"):HealthOrigin(failed));
    }
    public ShelfReport ReadHealth(){
        ShelfReport? result=null;
        ReadHome(()=>result=HealthSnapshot());
        return result!;
    }
    ShelfReport HealthSnapshot(){
        var control=Control();
        var plans=ShelfSchedules();
        if(plans.Length==0)return new(control.Intent,control.Generation,[]);
        var latest=new HashSet<(string,int,string)>();
        var data=new Dictionary<long,(string Result,DateTimeOffset? At,DateTimeOffset? Good,int[] Episodes,int[] Added,string Revision)>();
        if(MigrationTable("shelf_health")){
            using var q=Cmd("SELECT plan,result,checked_at,trusted,episodes,added,revision FROM shelf_health");
            using var r=q.ExecuteReader();
            DateTimeOffset? At(int n)=>r.IsDBNull(n)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(n)).ToOffset(TimeSpan.FromHours(8));
            while(r.Read())data.Add(r.GetInt64(0),(r.GetString(1),At(2),At(3),JsonSerializer.Deserialize<int[]>(r.GetString(4))!,
                JsonSerializer.Deserialize<int[]>(r.GetString(5))!,r.GetString(6)));
        }
        var rows=new List<ShelfHealth>(plans.Length);
        var paused=MigrationTable("feed_pause")?FeedPauses().Select(x=>x.Source).ToHashSet():[];
        var days=MigrationTable("bangumi_calendar")?BangumiEntries().ToDictionary(x=>x.Id,x=>x.Weekday):[];
        foreach(var plan in plans){
            var hit=plan.Hit;
            bool newest=latest.Add((hit.Show,hit.Season,hit.Source));
            bool has=data.TryGetValue(plan.Id,out var point);
            bool failed=plan.State=="待复核";
            string result=failed?"待复核":has?point.Result:"未检查";
            // Pre-upgrade failures have no trustworthy checkpoint to repair against.
            bool repair=control.Intent=="stopped"&&failed&&newest&&has&&point.Result=="待复核"&&point.Good.HasValue&&
                point.Revision==HealthOrigin(plan)&&!paused.Contains(hit.Source);
            if(repair){
                using var q=Cmd("""
                    SELECT 1 FROM source_page p JOIN source_list s ON s.id=p.provider JOIN shows a ON a.id=p.show
                    WHERE p.show=$0 AND p.season=$1 AND p.provider=$2 AND p.chosen=$3 AND p.revision=''
                    AND p.episodes='[]' AND s.enabled=1 AND a.tracking=1
                    """,hit.Show,hit.Season,hit.Source,hit.Link);
                var pin=PinnedSource(hit.Show,hit.Season);
                int subject=BangumiFor(hit.Show)??0;
                using var bound=Cmd("SELECT subject FROM shelf_schedule WHERE id=$0",plan.Id);
                repair=q.ExecuteScalar()!=null&&(pin==""||pin==hit.Source)&&!IsReviewBlocked(hit.Show)&&!IsShowRemoved(hit.Show)&&
                    Convert.ToInt32(bound.ExecuteScalar())==subject&&(plan.Weekday==0||days.GetValueOrDefault(subject)==plan.Weekday);
            }
            rows.Add(new ShelfHealth(plan.Id,hit.Show,hit.Season,hit.Title,hit.Source,hit.Provider,plan.Line,plan.State,result,
                plan.Note,point.At,point.Good,point.Episodes??[],point.Added??[],plan.Next,repair){
                    Revision=SweepHash(new{current=control.Generation,plan.Id,plan.Generation,plan.Last,point.Revision})});
        }
        return new(control.Intent,control.Generation,rows.ToArray());
    }
    public ShelfRepair PreviewRepair(ShelfHealth row,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        ShelfRepair? result=null;
        ReadHome(()=>result=InspectRepair(row,null,token).Preview);
        return result!;
    }
    (ShelfRepair Preview,ShelfSchedule Plan,FeedReport Report) InspectRepair(ShelfHealth row,SweepFiles? pins,CancellationToken token){
        ShelfStopped();
        token.ThrowIfCancellationRequested();
        var live=HealthSnapshot().Rows.SingleOrDefault(x=>x.Id==row.Id);
        if(live==null||!live.CanRepair||SweepHash(live)!=SweepHash(row))
            throw new InvalidOperationException("计划或代次已变化，请重新打开观察日报。");
        var plan=ShelfSchedules().Single(x=>x.Id==live.Id);
        var hit=plan.Hit;
        var show=ShelfShow(hit.Show,hit.Season);
        CurrentChoice(hit);
        var pack=CurrentPack(hit);
        var subject=BangumiFor(hit.Show)??0;
        var pin=PinnedSource(hit.Show,hit.Season);
        using(var q=Cmd("SELECT subject FROM shelf_schedule WHERE id=$0",plan.Id)){
            if(!show.Tracking||pack.Revision!=""||pack.Episodes.Length!=0||pin!=""&&pin!=hit.Source||
               Convert.ToInt32(q.ExecuteScalar())!=subject||
               plan.Weekday!=0&&!BangumiEntries().Any(x=>x.Id==subject&&x.Weekday==plan.Weekday))
                throw new InvalidOperationException("追踪、来源、更新日或映射已变化，不能恢复此行。");
        }
        var folder=SweepFolder(plan.File);
        using var local=pins==null?new SweepFiles(folder,token):null;
        var files=pins??local!;
        files.Pin(Path.GetFileName(plan.File));
        var report=ReadPack(hit,plan.File,plan.Line,plan.Offset,token);
        var episodes=report.Entries.Select(x=>x.Episode).ToArray();
        if(report.Status!="ok"||episodes.Length==0||live.Episodes.Except(episodes).Any())
            throw new InvalidDataException("当前快照内容不完整或缺少上次可信集号；请先核对原始记录。");
        using var changes=Cmd("""
            SELECT coalesce(max(id),0) FROM events WHERE kind IN
            ('PERMISSION','BANGUMI_BOUND','BANGUMI_UNBOUND','SOURCE_BIND','SHELF_ARM','SHELF_MAP','SHELF_CANCEL')
            """);
        string stamp=SweepHash(new{live.Revision,files.Digest,plan,subject,show,policy=SourcePolicyEpoch(),epoch=changes.ExecuteScalar()});
        token.ThrowIfCancellationRequested();
        return (new(live,episodes,episodes.Except(live.Episodes).ToArray(),stamp,Control().Generation),plan,report);
    }
    public int ApplyRepair(ShelfRepair preview,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        return Atomic(()=>{
            if(!preview.Row.CanRepair||preview.Generation!=Control().Generation||Control().Intent!="stopped")
                throw new InvalidOperationException("计划或代次已变化，请重新核对。");
            var plan=ShelfSchedules().SingleOrDefault(p=>p.Id==preview.Row.Id)??throw new InvalidOperationException("原计划不存在。");
            if(plan.State!="待复核")throw new InvalidOperationException("计划不再需要修复。");
            using(var q=Cmd("SELECT revision FROM shelf_health WHERE plan=$0",plan.Id))
                if(q.ExecuteScalar() as string!=HealthOrigin(plan))throw new InvalidOperationException("不能沿用其他工作区的计划。");
            using var files=new SweepFiles(SweepFolder(plan.File),token);
            var checkedInput=InspectRepair(preview.Row,files,token);
            if(SweepHash(checkedInput.Preview)!=SweepHash(preview))throw new InvalidOperationException("文件、权限或预检已变化，请重新预检。");
            var verified=checkedInput.Preview;
            SavePack(plan.Hit,plan.Line,plan.Offset,checkedInput.Report,false,verified.Added.Length);
            Exec("UPDATE shelf_schedule SET state='已修复',note='已手动恢复映射；原观察不再运行。' WHERE id=$0 AND state='待复核'",plan.Id);
            HealthCheckpoint(plan.Id,"已修复",DateTimeOffset.UtcNow,verified.Episodes,verified.Added);
            Event("SHELF_REPAIR",$"#{plan.Id} · 恢复 {verified.Episodes.Length} 集，新增 {verified.Added.Length} 集，未重启计划");
            token.ThrowIfCancellationRequested();
            return verified.Added.Length;
        });
    }
}
