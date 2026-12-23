namespace Xuji.Core;
public sealed record SeasonAudit(long RenderId,string Show,int Season,int Phase,DateTimeOffset Due,
    DateTimeOffset? Checked,int? Pending,int? Published,int? Members,string Status,int Failures){
    public string Next=>Due.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Last=>Checked?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"—";
    public string Display=>Checked is {} at&&DateTimeOffset.UtcNow-at>TimeSpan.FromMinutes(40)?"待刷新 · "+Status:Status;
}
public sealed partial class Store {
    void InitSeasonAudits()=>Exec("""
    CREATE TABLE IF NOT EXISTS season_audit(
      show_id TEXT NOT NULL,season INTEGER NOT NULL,render_id INTEGER NOT NULL,
      anchor INTEGER NOT NULL,due INTEGER NOT NULL,phase INTEGER NOT NULL DEFAULT 0,
      last_check INTEGER,pending INTEGER,published INTEGER,members INTEGER,
      status TEXT NOT NULL DEFAULT '待首查',failures INTEGER NOT NULL DEFAULT 0,
      PRIMARY KEY(show_id,season));
    CREATE INDEX IF NOT EXISTS season_audit_due ON season_audit(due);
    """);
    void ScheduleSeason(Delivery d,bool reset=true){
        InitSeasonAudits();
        var stamp=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Exec("INSERT INTO season_audit(show_id,season,render_id,anchor,due) VALUES($0,$1,$2,$3,$4) ON CONFLICT(show_id,season) "+
            (reset?"""
            DO UPDATE SET render_id=excluded.render_id,anchor=CASE WHEN phase=0 THEN anchor ELSE excluded.anchor END,due=MIN(due,excluded.due),
            phase=0,last_check=NULL,pending=NULL,published=NULL,members=NULL,status='待首查',failures=0
            """:"DO NOTHING"),d.Show,d.Season,d.RenderId,stamp,stamp+300000);
    }
    public void BackfillSeasonAudits()=>Atomic(()=>{
        InitSeasonAudits();
        foreach(var d in Deliveries().Where(x=>x.State=="回读一致").DistinctBy(x=>(x.Show,x.Season)))ScheduleSeason(d,false);
        return true;
    });
    public List<SeasonAudit> SeasonAudits(){
        InitSeasonAudits();
        var rows=new List<SeasonAudit>();
        using var c=Cmd("SELECT render_id,show_id,season,phase,due,last_check,pending,published,members,status,failures FROM season_audit ORDER BY due,show_id,season");
        using var r=c.ExecuteReader();
        int? Count(int i)=>r.IsDBNull(i)?null:r.GetInt32(i);
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),r.IsDBNull(5)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)),
            Count(6),Count(7),Count(8),r.GetString(9),r.GetInt32(10)));
        return rows;
    }
    public void RequestSeasonAudit(long id)=>Atomic(()=>{
        var d=VerifiedSample(id,true);
        var current=SeasonAudits().SingleOrDefault(x=>x.Show==d.Show&&x.Season==d.Season);
        if(current is {Status:"待立即核对" or "页面忙，等待复核" or "待重试"})return true;
        ScheduleSeason(d,false);
        Exec("UPDATE season_audit SET due=$0,last_check=NULL,pending=NULL,published=NULL,members=NULL,status='待立即核对' WHERE show_id=$1 AND season=$2",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),d.Show,d.Season);
        Event("SEASON_CHECK_REQUEST",id.ToString());return true;
    });
    public bool AuditNextSeason(DateTimeOffset now,long? expectedGeneration=null){
        InitSeasonAudits();
        var stamp=now.ToUnixTimeMilliseconds();
        using(var c=Cmd("SELECT 1 FROM season_audit WHERE due<=$0 LIMIT 1",stamp))if(c.ExecuteScalar()==null)return false;
        return Atomic(()=>{
            if(expectedGeneration!=null&&Control()!=("simulation",expectedGeneration.Value))return false;
            var next=SeasonAudits().FirstOrDefault(x=>x.Due<=now&&CanRunScope("upload",x.Show)&&
                Shows().Any(p=>p.Id==x.Show&&p.Tracking&&p.Download&&p.Upload));
            if(next==null)return false;
            var key=next.Show+" S"+next.Season;
            try{
                var d=VerifiedSample(next.RenderId,true);
                if(d.Show!=next.Show||d.Season!=next.Season)throw new InvalidOperationException("复核对象发生变化");
                var snap=WithCollectionPage(SampleAccount,()=>{
                    using var platform=new Store(db.DataSource+".simulated-platform.db");
                    platform.InitSampleArchive();
                    return platform.Atomic(()=>ReadSampleArchive(platform,d));
                });
                var plan=CollectionReview.Analyze(snap,DateTimeOffset.UtcNow);
                if(!plan.Verified)throw new InvalidOperationException(plan.Reason);
                var pending=snap.Archives.Count(a=>a.State=="review");
                var status=plan.Order.Length==0?"仅在审":!plan.Order.SequenceEqual(snap.Members)?"待排序或补入":"全序一致";
                using var cmd=Cmd("SELECT anchor FROM season_audit WHERE show_id=$0 AND season=$1",d.Show,d.Season);
                long anchor=Convert.ToInt64(cmd.ExecuteScalar());
                var phase=stamp<anchor+300000?0:stamp<anchor+900000?1:stamp<anchor+1800000?2:3;
                var due=phase switch{0=>anchor+300000,1=>anchor+900000,2=>anchor+1800000,_=>stamp+1800000};
                Exec("""
                  UPDATE season_audit SET phase=$0,due=$1,last_check=$2,pending=$3,published=$4,members=$5,status=$6,failures=0
                  WHERE show_id=$7 AND season=$8
                  """,phase,due,stamp,pending,plan.Order.Length,snap.MemberCount,status,d.Show,d.Season);
                Event("SEASON_CHECKED",key+" "+status+" pending="+pending+" public="+plan.Order.Length+" members="+snap.MemberCount);
            }catch(CollectionPageBusyException){
                var delay=PageDelay(next.Failures);
                Exec("UPDATE season_audit SET due=$0,failures=failures+1,status='页面忙，等待复核',last_check=NULL,pending=NULL,published=NULL,members=NULL WHERE show_id=$1 AND season=$2",
                    stamp+delay*1000,next.Show,next.Season);
                Event("SEASON_PAGE_BUSY",key+" "+delay+"s");
            }catch(Exception ex) when(ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or FormatException){
                var delay=Math.Min(300,15<<Math.Min(next.Failures,5));
                Exec("UPDATE season_audit SET due=$0,failures=failures+1,status='待重试',last_check=NULL,pending=NULL,published=NULL,members=NULL WHERE show_id=$1 AND season=$2",
                    stamp+delay*1000,next.Show,next.Season);
                Event("SEASON_RETRY",key+" "+ex.GetType().Name+" "+delay+"s");
            }
            return true;
        });
    }
}
