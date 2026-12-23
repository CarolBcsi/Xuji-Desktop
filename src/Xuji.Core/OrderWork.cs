using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record PendingOrder(long Id,long RenderId,string Show,int Season,long Generation,string Status,
    int Attempts,DateTimeOffset Due,string Note){
    public string Display=>$"#{Id} · {Show} S{Season} · {Status} · {Note}"+
        (Status is "待处理" or "等待页面"?$" · 下次 {Due.ToLocalTime():HH:mm:ss}":"");
}
public sealed partial class Store {
    // Explicitly confirmed orders only. Neither an audit nor a failed capture
    // creates permission to alter membership.
    void InitOrderWork()=>Exec("""
        CREATE TABLE IF NOT EXISTS order_work(
            id INTEGER PRIMARY KEY,render INTEGER NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,
            generation INTEGER NOT NULL,attempt TEXT NOT NULL,preview TEXT NOT NULL,
            status TEXT NOT NULL,due INTEGER NOT NULL,retries INTEGER NOT NULL DEFAULT 0,note TEXT NOT NULL DEFAULT '');
        CREATE UNIQUE INDEX IF NOT EXISTS order_work_active ON order_work(show_id,season,generation)
            WHERE status IN ('待处理','等待页面');
        CREATE INDEX IF NOT EXISTS order_work_due ON order_work(status,due);
        """);
    public List<PendingOrder> PendingOrders(){
        if(!MigrationTable("order_work"))return [];
        var list=new List<PendingOrder>();
        using var c=Cmd("""
            SELECT id,render,show_id,season,generation,status,retries,due,note
            FROM order_work ORDER BY id DESC LIMIT 100
            """);
        using var r=c.ExecuteReader();
        var current=Control();
        while(r.Read()){
            var status=r.GetString(5);var message=r.GetString(8);
            if(status is "待处理" or "等待页面"&&current!=("simulation",r.GetInt64(4))){
                status="已失效";message="队列已停止或换代，请重新预览";
            }
            list.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetString(2),r.GetInt32(3),r.GetInt64(4),status,r.GetInt32(6),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)),message));
        }
        return list;
    }
    public CollectionSnapshot OrderPreview(PendingOrder selected){
        using var q=Cmd("SELECT preview FROM order_work WHERE id=$0 AND render=$1 AND show_id=$2 AND season=$3 AND generation=$4 AND status='回读一致'",
            selected.Id,selected.RenderId,selected.Show,selected.Season,selected.Generation);
        if(q.ExecuteScalar() is not string json||JsonSerializer.Deserialize<CollectionSnapshot>(json,EvidenceJson) is not {} preview||
            (preview.Account,preview.Show,preview.Season)!=(SampleAccount,selected.Show,selected.Season))
            throw new InvalidDataException("未找到该任务的原始确认，需重新核实");
        return preview;
    }
    public long QueueSampleOrder(long render,CollectionSnapshot preview,long expectedGeneration){
        var proof=JsonSerializer.Serialize(preview);
        return Atomic(()=>{
            if(Control()!=("simulation",expectedGeneration))throw new InvalidOperationException("停机或代次已变化，请重做预览");
            var d=VerifiedSample(render,true);
            var plan=CollectionReview.Analyze(preview,DateTimeOffset.UtcNow);
            if(!plan.Verified||plan.Order.Length==0||plan.Order.SequenceEqual(preview.Members)||
              (preview.Account,preview.Show,preview.Season)!=(SampleAccount,d.Show,d.Season)||
              !preview.Archives.Any(a=>a.Aid==d.Aid&&a.Episode==d.Episode))
                throw new InvalidOperationException("核对稿件或成员后再确认，当前没有可执行变更");
            InitOrderWork();
            using(var existing=Cmd("SELECT id,preview FROM order_work WHERE show_id=$0 AND season=$1 AND generation=$2 AND status IN ('待处理','等待页面')",d.Show,d.Season,expectedGeneration))
            using(var r=existing.ExecuteReader())if(r.Read()){
                if(r.GetString(1)==proof)return r.GetInt64(0);
                throw new InvalidOperationException("同季已有确认，请先核对排队记录");
            }
            Exec("INSERT INTO order_work(render,show_id,season,generation,attempt,preview,status,due) VALUES($0,$1,$2,$3,$4,$5,'待处理',$6)",
                render,d.Show,d.Season,expectedGeneration,d.Attempt,proof,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            using var query=Cmd("SELECT last_insert_rowid()");
            var id=(long)query.ExecuteScalar()!;
            Event("ORDER_QUEUED",$"#{id} {d.Show} S{d.Season}");return id;
        });
    }
    public bool CancelSampleOrder(long id)=>Atomic(()=>{
        if(!MigrationTable("order_work"))return false;
        using var cmd=Cmd("UPDATE order_work SET status='已取消',note='手动取消，未再尝试' WHERE id=$0 AND status IN ('待处理','等待页面')",id);
        if(cmd.ExecuteNonQuery()!=1)return false;
        Event("ORDER_CANCELLED","#"+id);return true;
    });
    public bool ProcessSampleOrder(DateTimeOffset now,long generation){
        if(Control()!=("simulation",generation)||!MigrationTable("order_work"))return false;
        var ms=now.ToUnixTimeMilliseconds();
        const string due=" FROM order_work WHERE status IN ('待处理','等待页面') AND generation=$0 AND due<=$1 ORDER BY due,id LIMIT 1";
        using(var exists=Cmd("SELECT 1"+due,generation,ms))if(exists.ExecuteScalar()==null)return false;
        return Atomic(()=>{
            if(Control()!=("simulation",generation))return false;
            long id,render;string json,attempt;int failures;
            using(var c=Cmd("SELECT id,render,preview,attempt,retries"+due,generation,ms))
            using(var r=c.ExecuteReader()){
                if(!r.Read())return false;
                id=r.GetInt64(0);render=r.GetInt64(1);json=r.GetString(2);attempt=r.GetString(3);failures=r.GetInt32(4);
            }
            void Update(string status,string message,int delay=0){
                Exec("UPDATE order_work SET status=$0,note=$1,due=$2,retries=retries+$3 WHERE id=$4",status,message,ms+delay*1000,delay>0?1:0,id);
                Event("ORDER_STATUS",$"#{id} {status} {message}");
            }
            try{
                var d=VerifiedSample(render,true);
                var preview=JsonSerializer.Deserialize<CollectionSnapshot>(json,EvidenceJson)??throw new JsonException();
                var plan=CollectionReview.Analyze(preview,now);
                if(!plan.Verified||plan.Order.Length==0||d.Attempt!=attempt||!preview.Archives.Any(x=>x.Aid==d.Aid&&x.Episode==d.Episode))
                    throw new InvalidOperationException("尝试变化或确认已过期");
                WithCollectionPage(SampleAccount,()=>{
                    using var platform=new Store(db.DataSource+".simulated-platform.db");
                    platform.InitSampleArchive();
                    var saved=platform.Atomic(()=>{
                        var fresh=ReadSampleArchive(platform,d);
                        if((fresh.Account,fresh.Show,fresh.Season,fresh.Collection)!=(preview.Account,preview.Show,preview.Season,preview.Collection)||
                            !fresh.Archives.SequenceEqual(preview.Archives))throw new InvalidOperationException("稿件身份或状态变化");
                        // A process may have died after the sidecar committed.
                        if(fresh.Members.SequenceEqual(plan.Order))return false;
                        if(!fresh.Members.SequenceEqual(preview.Members))throw new InvalidOperationException("成员变化");
                        SaveOrder(platform,d,fresh,plan.Order);
                        return true;
                    });
                    var after=platform.Atomic(()=>ReadSampleArchive(platform,d));
                    if(!CollectionReview.Confirm(preview,after,DateTimeOffset.UtcNow))
                        throw new InvalidOperationException("回读不一致");
                    ScheduleSeason(d);
                    Update("回读一致",saved?"已保存并重新读取成员":"现有顺序已符合，未重复写入");
                    return true;
                });
            }catch(CollectionPageBusyException){
                int delay=PageDelay(failures);
                if(failures>=10)Update("待核实","页面持续忙，需重新预览");
                else Update("等待页面",$"未保存，{delay} 秒后重试",delay);
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or JsonException or ArgumentException
                    or IOException or SqliteException{SqliteErrorCode:5 or 6}){
                Update("待核实","确认或回读条件不满足，请重新预览 · "+e.GetType().Name);
            }
            return true;
        });
    }
}
