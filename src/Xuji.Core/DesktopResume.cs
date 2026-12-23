using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// A desktop checkpoint is a comparison aid, never an authorization, lease,
// submission receipt or continuity sample. Retain only the latest checkpoint.
public sealed record ResumeItem(string Kind,string Id,string Label,string Key,string State,string Receipt="");
public sealed record ResumeDiff(string Kind,string Id,string Label,string Before,string Now,string Change);
public sealed record ResumeView(long Generation,long Revision,int Pid,string Session,string Status,bool CanRecord,bool SameWorker,
    string Since,long Events,ResumeDiff[] Rows){
    public int Warnings=>Rows.Count(x=>x.Change=="需复核");
}
public sealed partial class Store {
    sealed record ResumePoint(long Time,long Generation,int Pid,long Started,string Build,long Event,string Anchor,ResumeItem[] Rows);
    static string ResumeHash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    (long Revision,ResumePoint? Point) ReadPoint(){
        if(!MigrationTable("desktop_resume"))return (0,null);
        using var q=Cmd("SELECT revision,payload,digest FROM desktop_resume WHERE id=1");
        using var r=q.ExecuteReader();
        if(!r.Read())return (0,null);
        var rev=r.GetInt64(0);var json=r.GetString(1);
        if(rev<1||ResumeHash(new{rev,json})!=r.GetString(2))throw new InvalidDataException("接续点校验失败，保留原记录，请核对备份。");
        var point=JsonSerializer.Deserialize<ResumePoint>(json)??throw new InvalidDataException("接续点不可读。");
        return (rev,point);
    }
    string EventAnchor(long id){
        if(id==0)return "";
        using var q=Cmd("SELECT at,kind,detail FROM events WHERE id=$0",id);
        using var r=q.ExecuteReader();
        return r.Read()?ResumeHash(new[]{r.GetString(0),r.GetString(1),r.GetString(2)}):"missing";
    }
    ResumeItem[] ResumeRows(){
        var rows=new List<ResumeItem>();
        // Query only columns required for identity and progress. Never initialize missing business tables.
        if(MigrationTable("local_intake")){
            using var q=Cmd("SELECT id,show_id,season,episode,digest,tail_hash,state,render_id FROM local_intake ORDER BY id");
            using var r=q.ExecuteReader();
            while(r.Read()){
                string label=$"{r.GetString(1)} S{r.GetInt32(2)}E{r.GetInt32(3)}";
                rows.Add(new("接收",r.GetInt64(0).ToString(),label,ResumeHash(new[]{label,r.GetString(4),r.GetString(5)}),
                    r.GetInt64(7)>0?$"转渲染 #{r.GetInt64(7)}":Stage(r.GetString(6))));
            }
        }
        if(MigrationTable("render_jobs")){
            using var q=Cmd("SELECT id,show_id,source_hash,tail_hash,state,output FROM render_jobs ORDER BY id");
            using var r=q.ExecuteReader();
            while(r.Read())rows.Add(new("渲染",r.GetInt64(0).ToString(),r.GetString(1),
                ResumeHash(new[]{r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(5)}),Stage(r.GetString(4))));
        }
        if(MigrationTable("sample_transfer")){
            using var q=Cmd("SELECT render_id,state,bytes,total FROM sample_transfer ORDER BY render_id");
            using var r=q.ExecuteReader();
            while(r.Read())rows.Add(new("传输",r.GetInt64(0).ToString(),"渲染 #"+r.GetInt64(0),ResumeHash(r.GetInt64(3)),
                $"{r.GetString(1)} · {r.GetInt64(2):N0}/{r.GetInt64(3):N0} B"));
        }
        if(MigrationTable("sample_delivery")){
            using var q=Cmd("SELECT render_id,show_id,season,episode,digest,result FROM sample_delivery ORDER BY render_id");
            using var r=q.ExecuteReader();
            while(r.Read()){
                string label=$"{r.GetString(1)} S{r.GetInt32(2)}E{r.GetInt32(3)}";
                rows.Add(new("回读",r.GetInt64(0).ToString(),label,ResumeHash(new[]{label,r.GetString(4)}),
                    r.GetString(5)==""?"已绑定，待回读":r.GetString(5)));
            }
        }
        if(MigrationTable("offline_submissions")){
            using var q=Cmd("SELECT attempt,account,show_id,season,episode,version,state,aid,bvid,accepted_at FROM offline_submissions ORDER BY attempt");
            using var r=q.ExecuteReader();
            while(r.Read()){
                var proof=r.GetString(6)=="accepted"?ResumeHash(new{aid=r.GetInt64(7),bvid=r.GetString(8),at=r.GetString(9)}):"";
                rows.Add(new("模拟受理",r.GetString(0),$"{r.GetString(2)} S{r.GetInt32(3)}E{r.GetInt32(4)}",
                    ResumeHash(new{a=r.GetString(1),s=r.GetString(2),n=r.GetInt32(3),e=r.GetInt32(4),v=r.GetString(5)}),
                    Stage(r.GetString(6))+(proof==""?"":" · "+r.GetString(8)),proof));
            }
        }
        return rows.ToArray();
        static string Stage(string s)=>s switch{
            "queued"=>"排队中","running"=>"渲染中","copying"=>"正在接收","completed"=>"已出片","ready"=>"就绪",
            "retry"=>"等待重试","review" or "needs_review"=>"需复核","cancelled"=>"已取消","unknown" or "intent"=>"待核实",
            "accepted"=>"模拟已受理","throttled"=>"额度受限","rejected"=>"已拒绝","retry_ready"=>"等待再提交",_=>s};
    }
    internal static ResumeDiff[] CompareResume(ResumeItem[] previous,ResumeItem[] current,bool baseline){
        var before=previous.ToDictionary(x=>(x.Kind,x.Id));
        var items=new List<ResumeDiff>();
        foreach(var x in current){
            before.Remove((x.Kind,x.Id),out var old);
            var delta=old==null?(baseline?"新增":"当前"):
                old.Key!=x.Key||old.Receipt!=""&&old.Receipt!=x.Receipt?"需复核":old.State!=x.State?"已变化":"未变化";
            items.Add(new(x.Kind,x.Id,x.Label,old?.State??"—",x.State,delta));
        }
        foreach(var x in before.Values)items.Add(new(x.Kind,x.Id,x.Label,x.State,"记录缺失","需复核"));
        return items.OrderBy(x=>x.Change switch{"需复核"=>0,"已变化"=>1,"新增"=>2,_=>3}).ToArray();
    }

    public ResumeView DesktopResume(string worker){
        ResumeView? result=null;
        ReadHome(()=>result=BuildResume(worker).View);
        return result!;
    }
    (ResumeView View,ResumePoint Current) BuildResume(string worker){
        var (intent,generation)=Control();
        var (revision,prior)=ReadPoint();
        var rows=ResumeRows();
        using var tail=Cmd("SELECT IFNULL(MAX(id),0) FROM events");
        long last=Convert.ToInt64(tail.ExecuteScalar());
        var beat=ReadWorkerBeat();
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string status="已停止；只看记录";
        bool healthy=false;
        if(intent=="simulation"){
            if(beat==null||beat.Generation!=generation)status="等待本轮后台心跳";
            else{
                var live=beat.Owner.Pid>0?WorkerIdentity.Find(beat.Owner.Pid):null;
                var state=RecoveryDecision.Decide(beat,generation,worker,live,now,false,false);
                status=state.State=="running"?state.Message:live==null?"未确认后台进程，无法证明接续":state.Message;
                if(state.State=="running"){
                    healthy=Path.IsPathFullyQualified(worker)&&Path.GetFileName(worker).Equals("Xuji.Worker.exe",StringComparison.OrdinalIgnoreCase)
                        &&File.Exists(worker)&&WorkerHealth.Fingerprint(worker)==beat.Fingerprint&&beat.Due==0&&beat.Ticket=="";
                    if(!healthy)status="安装文件或后台身份已变，请核实";
                }
            }
        }
        var current=new ResumePoint(now,generation,beat?.Owner.Pid??0,beat?.Owner.StartTicks??0,beat?.Fingerprint??"",last,EventAnchor(last),rows);
        var changes=CompareResume(prior?.Rows??[],rows,prior!=null);
        long delta=0;
        var valid=true;
        if(prior!=null){
            using var count=Cmd("SELECT count(*) FROM events WHERE id>$0",prior.Event);
            delta=Convert.ToInt64(count.ExecuteScalar());
            valid=prior.Time<=now&&last>=prior.Event&&EventAnchor(prior.Event)==prior.Anchor&&last-prior.Event==delta;
        }
        bool same=healthy&&prior!=null&&valid&&prior.Generation==generation&&prior.Pid==current.Pid&&
            prior.Started==current.Started&&prior.Build==current.Build;
        if(!valid)status+=" · 时间或日志有缺口";
        bool warning=changes.Any(x=>x.Change=="需复核");
        if(warning)status+=" · 任务身份、记录或已受理凭据变化";
        string since=prior==null?"未记录接续点":DateTimeOffset.FromUnixTimeMilliseconds(prior.Time).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+
            $" · 代次 {prior.Generation} · PID {prior.Pid}";
        return (new(generation,revision,healthy?current.Pid:0,ResumeHash(new{current.Pid,current.Started,current.Build}),status,healthy&&valid&&!warning,same,since,delta,changes),current);
    }
    public void RecordDesktopResume(string worker,ResumeView shown)=>Atomic(()=>{
        var (view,current)=BuildResume(worker);
        if(!view.CanRecord||!shown.CanRecord||view.Generation!=shown.Generation||view.Session!=shown.Session||view.Revision!=shown.Revision)
            throw new InvalidOperationException("接续状态已变化或后台未核实，请刷新。");
        var rev=checked(view.Revision+1);
        var json=JsonSerializer.Serialize(current);
        Exec("CREATE TABLE IF NOT EXISTS desktop_resume(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,payload TEXT NOT NULL,digest TEXT NOT NULL)");
        Exec("INSERT OR REPLACE INTO desktop_resume VALUES(1,$0,$1,$2)",rev,json,ResumeHash(new{rev,json}));
        return true;
    });
}
