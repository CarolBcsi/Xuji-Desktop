using System.Reflection;
using System.Security.Cryptography;

namespace Xuji.Core;

public sealed record ContinuitySample(long Id,long At,long Generation,string Host,string Code,long Through,long Revision,
    string Fault,string Unresolved,int Receipts);
public sealed record ContinuityReport(long Count,long CleanMilliseconds,string Reset,string Unresolved,string Next,
    long? LastSuccess,long? FirstError,long? Recovered,long? LastCodeChange,ContinuitySample? Latest){
    static string Time(long? ms)=>ms==null?"暂无":DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
    public string LastBusiness {get;init;}="暂无已证实业务";
    public string Brief=>$"业务成功 {LastBusiness} · 最后正常 {Time(LastSuccess)} · 首错 {Time(FirstError)} · 恢复 {Time(Recovered)} · 代码变化 {Time(LastCodeChange)} · 重置：{Reset} · 未决：{(Latest==null?"无样本":Unresolved==""?"未检出":Unresolved)} · 下一步：{Next}";
    // Even a full-length fixture is not evidence of live business.
    public bool ProductionAccepted=>false;
    public bool OfflineDurationReached=>CleanMilliseconds>=86_400_000;
}
public sealed record ContinuityPage(long After,long Through,IReadOnlyList<EventRow> Events,bool More){
    public long Revision {get;init;}
    public long PriorId {get;init;}
    public long SampleAfter {get;init;}
    public long SampleThrough {get;init;}
    public IReadOnlyList<ContinuitySample> Samples {get;init;}=[];
    public bool Gap {get;init;}
}

public static class ContinuityRules {
    public static ContinuityReport Inspect(IEnumerable<ContinuitySample> samples,long now,bool active,long generation,long revision){
        long count=0;
        long? start=null,success=null,firstError=null,recovered=null,change=null;
        ContinuitySample? previous=null;
        string reset="等待首个离线样本";
        foreach(var s in samples){
            count++;
            bool codeChanged=previous!=null&&previous.Code!=s.Code;
            if(codeChanged)change=s.At;
            string cause=previous switch{
                null when s.Id!=1=>"历史前缀缺失",
                null=>"首次采样",
                _ when previous.Id+1!=s.Id||previous.Revision!=s.Revision||s.Through<previous.Through=>"样本或业务历史截断",
                _ when s.Generation!=previous.Generation=>"停机或代次变化",
                _ when codeChanged=>"运行代码变化",
                _ when previous.Host!=s.Host=>"后台进程换代",
                _ when s.At<=previous.At=>"时钟回拨",
                _ when s.At-previous.At>150_000=>"采样间隔超过 150 秒",
                _=>""
            };
            if(cause!=""){
                reset=cause;start=null;
                // A clean sample on the far side of a discontinuity cannot
                // prove that an unobserved incident was resolved.
                success=firstError=recovered=null;
            }
            if(s.Fault!=""||s.Unresolved!=""||s.Code==""||s.Host==""||s.Through<=0){
                reset=s.Fault!=""?s.Fault:s.Unresolved!=""?s.Unresolved:"缺少工作事件或代码证据";
                if(firstError==null||recovered!=null){firstError=s.At;recovered=null;}
                start=null;
            }else{
                start??=s.At;
                success=s.At;
                if(firstError!=null)recovered??=s.At;
            }
            previous=s;
        }
        if(!active){start=null;reset="已停机，未继续采样";}
        else if(previous is {} last){
            if(generation!=last.Generation){start=null;reset="代次已变，等待新样本";}
            else if(last.Revision!=revision){start=null;reset="历史发生删除或改写，等待新样本";}
            else if(now<last.At||now-last.At>150_000){start=null;reset="最新样本缺失、过期或时钟异常";}
        }
        var next=!active?"按需手动启动离线队列":previous==null?"等待 Worker 首次记录":
            start==null?"核对未决项、故障及 Worker 状态，再重新计时":"继续采样并核对业务回执；不得作为实盘验收";
        return new(count,start==null?0:previous!.At-start.Value,reset,previous?.Unresolved??"",next,success,firstError,recovered,change,previous);
    }
}

public sealed partial class Store {
    static readonly string ContinuityHost=Guid.NewGuid().ToString("N");
    static string ContinuityCode(){
        try{
            // Loaded module IDs distinguish different builds. Recheck worker and core files
            // on disk as well, including a change back to a previous sampled binary.
            var modules=new[]{typeof(Store).Assembly,Assembly.GetEntryAssembly()}.OfType<Assembly>().Distinct();
            var parts=new List<string>{InstalledVersion??"local"};
            foreach(var assembly in modules){
                parts.Add(assembly.ManifestModule.ModuleVersionId.ToString("N"));
                if(assembly.Location.Length==0)continue;
                using var stream=File.OpenRead(assembly.Location);
                parts.Add(Convert.ToHexString(SHA256.HashData(stream)));
            }
            return string.Join("/",parts);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return "";}
    }
    // Match sqlite_master's canonical text as well as the trigger name.
    internal static readonly string[] ContinuityTriggers=[
        "CREATE TRIGGER continuity_event_deleted AFTER DELETE ON events BEGIN UPDATE continuity_meta SET revision=revision+1,cursor=0; END",
        "CREATE TRIGGER continuity_event_changed AFTER UPDATE ON events BEGIN UPDATE continuity_meta SET revision=revision+1,cursor=0; END",
        "CREATE TRIGGER continuity_sample_deleted AFTER DELETE ON continuity_sample BEGIN UPDATE continuity_meta SET revision=revision+1; END",
        "CREATE TRIGGER continuity_sample_changed AFTER UPDATE ON continuity_sample BEGIN UPDATE continuity_meta SET revision=revision+1; END"
    ];
    void InitContinuity(){
        if(ContinuityNumber("SELECT count(*) FROM sqlite_master WHERE name IN ('continuity_meta','continuity_sample','continuity_event_deleted','continuity_event_changed','continuity_sample_deleted','continuity_sample_changed','continuity_receipt_events')")==7)return;
        Exec("""
        CREATE TABLE IF NOT EXISTS continuity_meta(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,cursor INTEGER NOT NULL);
        INSERT OR IGNORE INTO continuity_meta VALUES(1,0,0);
        CREATE TABLE IF NOT EXISTS continuity_sample(id INTEGER PRIMARY KEY AUTOINCREMENT,stamp INTEGER NOT NULL,
          generation INTEGER NOT NULL,host TEXT NOT NULL,code TEXT NOT NULL,through_id INTEGER NOT NULL,revision INTEGER NOT NULL,
          fault TEXT NOT NULL,unresolved TEXT NOT NULL,receipts INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS continuity_receipt_events ON events(detail) WHERE kind='OFFLINE_SUBMISSION_ACCEPTED';
        """);
        foreach(var ddl in ContinuityTriggers)Exec(ddl.Replace("CREATE TRIGGER ","CREATE TRIGGER IF NOT EXISTS "));
    }
    long ContinuityNumber(string sql,params object[] args){using var c=Cmd(sql,args);return Convert.ToInt64(c.ExecuteScalar());}
    long ContinuityRevision()=>ContinuityNumber("SELECT revision FROM continuity_meta");
    IEnumerable<ContinuitySample> ContinuityRows(bool lastOnly=false){
        using var c=Cmd("SELECT * FROM continuity_sample ORDER BY id"+(lastOnly?" DESC LIMIT 1":""));
        using var r=c.ExecuteReader();
        while(r.Read())yield return SampleRow(r);
    }
    static ContinuitySample SampleRow(Microsoft.Data.Sqlite.SqliteDataReader r)=>
        new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetString(3),r.GetString(4),
            r.GetInt64(5),r.GetInt64(6),r.GetString(7),r.GetString(8),r.GetInt32(9));
    public bool SampleContinuity(DateTimeOffset now,long generation){
        InitContinuity();
        var stamp=now.ToUnixTimeMilliseconds();
        bool Due(ContinuitySample? last)=>last==null||last.Generation!=generation||last.Host!=ContinuityHost||
            stamp<last.At||stamp-last.At>=45_000;
        if(!Due(ContinuityRows(true).FirstOrDefault()))return false;
        var fingerprint=ContinuityCode();
        return Atomic(()=>{
            if(Control()!=("simulation",generation))return false;
            var prior=ContinuityRows(true).FirstOrDefault();
            if(!Due(prior))return false;
            var revision=ContinuityRevision();
            var through=ContinuityNumber("SELECT COALESCE(MAX(id),0) FROM events");
            var from=prior?.Through??0;
            var issues=new List<string>();
            void Count(string table,string condition,string label){
                if(ContinuityNumber("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$0",table)==0)return;
                var n=ContinuityNumber($"SELECT COUNT(*) FROM {table} WHERE {condition}");
                if(n>0)issues.Add(label+" "+n);
            }
            Count("catalog_watch","active=1 AND failures>0 AND generation=(SELECT generation FROM control)","监测失败");
            Count("local_inbox","state='待核实'","到件待核");
            Count("receipt_recheck","failures>0","受理待回读");
            Count("sample_delivery","result<>'' AND result<>'回读一致'","交付待核");
            Count("local_intake","state IN ('review','retry')","接收异常");
            Count("render_jobs","state='needs_review'","渲染待核");
            Count("sample_transfer","state IN ('校验失败','传输异常','已中断')","传输待核");
            Count("season_audit","failures>0 OR status='待排序或补入'","合集待核");
            Count("offline_submissions","state IN ('unknown','intent','rejected')","受理待核");
            InitSubmissions();InitQuota();
            Count("offline_submissions","""
                state='throttled' AND NOT EXISTS (
                  SELECT 1 FROM refusal_history h JOIN offline_hold g ON g.account=h.account
                  WHERE h.attempt=offline_submissions.attempt AND h.account=offline_submissions.account
                    AND h.code IN (-702,137022) AND g.due>0)
                ""","限额缺回执或恢复时间");
            var receipts=ContinuityNumber("SELECT COUNT(*) FROM offline_submissions WHERE state='accepted'");
            Count("offline_submissions","state='accepted' AND (aid<=0 OR bvid='' OR accepted_at='' OR (SELECT count(*) FROM events WHERE kind='OFFLINE_SUBMISSION_ACCEPTED' AND detail=attempt)<>1)","回执缺证据");
            var orphans=ContinuityNumber("SELECT count(*) FROM events WHERE kind='OFFLINE_SUBMISSION_ACCEPTED' AND NOT EXISTS(SELECT 1 FROM offline_submissions WHERE attempt=events.detail AND state='accepted')");
            if(orphans>0)issues.Add("孤立受理事件 "+orphans);
            using var fault=Cmd("""
              SELECT kind FROM events WHERE id>$0 AND (kind IN ('INTAKE_FAILED','RENDER_REVIEW','SEASON_RETRY',
              'OFFLINE_SUBMISSION_UNKNOWN','TRANSFER_FAILED','CATALOG_HOLD','OFFLINE_READBACK_DEFERRED','OFFLINE_RECOVERY_DEFERRED') OR
              (kind='OFFLINE_SUBMISSION_REFUSED' AND detail NOT LIKE '% code=-702' AND detail NOT LIKE '% code=137022') OR
              (kind='SAMPLE_RESULT' AND (detail LIKE '%需核实%' OR detail LIKE '%证据不符%'))) ORDER BY id LIMIT 1
              """,from);
            var error=fault.ExecuteScalar() as string??"";
            if(through<from||ContinuityNumber("SELECT count(*) FROM events WHERE id>$0",from)!=through-from)
                error="业务事件缺失";
            Exec("INSERT INTO continuity_sample(stamp,generation,host,code,through_id,revision,fault,unresolved,receipts) VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
                stamp,generation,ContinuityHost,fingerprint,through,revision,error,string.Join("；",issues),receipts);
            return true;
        });
    }
    ContinuityReport SummarizeContinuity(long now){
        var state=Control();
        var report=ContinuityRules.Inspect(ContinuityRows(),now,state.Intent=="simulation",state.Generation,ContinuityRevision());
        using var q=Cmd("""
            SELECT id,at,kind FROM events WHERE id<=$0 AND (
              kind IN ('CATALOG_APPLIED','INBOX_HANDOFF','INTAKE_READY','RENDER_COMPLETED','SAMPLE_TRANSFERRED',
                       'OFFLINE_SUBMISSION_ACCEPTED','SAMPLE_ORDER_VERIFIED')
              OR (kind='SAMPLE_RESULT' AND detail LIKE '% 回读一致')) ORDER BY id DESC LIMIT 1
            """,report.Latest?.Through??0);
        using var r=q.ExecuteReader();
        return r.Read()?report with{LastBusiness=$"#{r.GetInt64(0)} {r.GetString(2)} {r.GetString(1)}"}:report;
    }
    public ContinuityReport Continuity(DateTimeOffset now){
        InitContinuity();
        return Atomic(()=>SummarizeContinuity(now.ToUnixTimeMilliseconds()));
    }
}
