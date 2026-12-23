using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed record SeasonRepairTask(long Id,string Account,string Show,int Season,string OldId,string Target,
    string State,int Verified,int Total,int Retries,long Due,string Message){
    public string Label=>$"#{Id} · {Account} · {State} · {(OldId==""?"新建":OldId)} → {(Target==""?"待绑定":Target)} · 已核 {Verified}/{Total} · {Message}";
}

public sealed partial class Store {
    void InitSeasonQueue()=>Exec("""
        CREATE TABLE IF NOT EXISTS season_repair_queue(
          id INTEGER PRIMARY KEY,account TEXT NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,
          old_id TEXT NOT NULL,target TEXT NOT NULL DEFAULT '',state TEXT NOT NULL DEFAULT '待复查',
          verified INTEGER NOT NULL DEFAULT 0,total INTEGER NOT NULL,retries INTEGER NOT NULL DEFAULT 0,
          due INTEGER NOT NULL DEFAULT 0,message TEXT NOT NULL DEFAULT '待后台核实目录与旧 ID',
          approval TEXT NOT NULL,fingerprint TEXT NOT NULL,UNIQUE(account,show_id,season));
        """);

    public List<SeasonRepairTask> SeasonRepairs(){
        if(!MigrationTable("season_repair_queue"))return [];
        using var cmd=Cmd("""
            SELECT id,account,show_id,season,old_id,target,state,verified,total,retries,due,message
            FROM season_repair_queue ORDER BY due,id
            """);
        using var r=cmd.ExecuteReader();
        var rows=new List<SeasonRepairTask>();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetString(4),
            r.GetString(5),r.GetString(6),r.GetInt32(7),r.GetInt32(8),r.GetInt32(9),r.GetInt64(10),r.GetString(11)));
        return rows;
    }
    static string SeasonProof(SeasonRepairInput x){
        if(x.Snapshot==null)throw new InvalidDataException("模拟快照缺失。");
        var json=JsonSerializer.SerializeToUtf8Bytes(x with{Snapshot=x.Snapshot with{Captured=DateTimeOffset.UnixEpoch}});
        return Convert.ToHexString(SHA256.HashData(json));
    }
    static SeasonRepairDecision RequireSeasonPlan(SeasonRepairInput x,DateTimeOffset now){
        var snap=x.Snapshot;
        if(snap==null||string.IsNullOrWhiteSpace(snap.Account)||x.OldId==null||x.Permission==null||
           x.Aliases==null||x.Aliases.Any(a=>a==null)||x.Pages==null||x.Directory==null||
           x.Directory.Any(d=>d==null||string.IsNullOrWhiteSpace(d.Id)||string.IsNullOrWhiteSpace(d.Title))||
           snap.Members==null||snap.Archives==null||x.Media is {Frames:null})
            throw new InvalidDataException("模拟目录证据不全。");
        if((snap.Account!="sample-dream"&&!snap.Account.StartsWith("sample-dream-",StringComparison.Ordinal))||
           snap.Show!="dream"||snap.Season!=1||x.Media?.VerifiedJpeg!=null)
            throw new InvalidOperationException("后台合集演练仅使用梦幻之境的离线模拟账号和合成素材。");
        var plan=SeasonRepair.Evaluate(x,now);
        if(!plan.Allowed)throw new InvalidOperationException(plan.Reason);
        if(x.QuotaHold||plan.Create&&x.OldId!=""&&snap.Collection!=x.OldId)
            throw new InvalidOperationException("限额未解除或待重建旧 ID 与档案不符。");
        if(!snap.Archives.Any(a=>a.Episode==x.Episode&&a.State=="public")||
           snap.Archives.Any(a=>a.Episode>x.Episode&&a.State=="public"))
            throw new InvalidOperationException("须先核实最新集公开状态。");
        return plan;
    }
    public long QueueSeasonRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread)=>
        ScheduleRepair(preview,reread,null);
    public long RetrySeasonRepair(SeasonRepairTask previous,SeasonRepairInput preview,Func<SeasonRepairInput> reread)=>
        ScheduleRepair(preview,reread,previous);
    long ScheduleRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread,SeasonRepairTask? retry){
        RequireSeasonPlan(preview,DateTimeOffset.UtcNow);
        var proof=SeasonProof(preview);
        return Atomic(()=>{
            var fresh=reread();
            var plan=RequireSeasonPlan(fresh,DateTimeOffset.UtcNow);
            var s=fresh.Snapshot;
            if(s.Captured<preview.Snapshot.Captured||proof!=SeasonProof(fresh))
                throw new InvalidOperationException("目录、旧 ID、稿件或权限变化，请重新预检。");
            if(!Dispatch().Upload)throw new InvalidOperationException("当前模式不允许模拟合集写入。");
            InitSeasonQueue();
            var old=SeasonRepairs().SingleOrDefault(x=>(x.Account,x.Show,x.Season)==(s.Account,s.Show,s.Season));
            if(retry!=null&&(old!=retry||retry.State!="待核实"))throw new InvalidOperationException("任务已变化，请刷新队列。");
            if(old!=null){
                using var q=Cmd("SELECT fingerprint FROM season_repair_queue WHERE id=$0",old.Id);
                if(q.ExecuteScalar() as string!=proof)throw new InvalidOperationException("已有不同修复计划，不能替换。");
                if(retry==null)return old.Id;
                Exec("UPDATE season_repair_queue SET state='待复查',approval=$0,retries=0,due=0,message='人工复核后重新检查' WHERE id=$1",
                    JsonSerializer.Serialize(fresh),old.Id);
                Event("SEASON_REPAIR_RETRY",old.Id.ToString());
                return old.Id;
            }
            Exec("""
                INSERT INTO season_repair_queue(account,show_id,season,old_id,total,approval,fingerprint)
                VALUES($0,$1,$2,$3,$4,$5,$6)
                """,s.Account,s.Show,s.Season,fresh.OldId,plan.PublicOrder.Length,JsonSerializer.Serialize(fresh),proof);
            using var last=Cmd("SELECT last_insert_rowid()");
            var id=(long)last.ExecuteScalar()!;
            Event("SEASON_REPAIR_QUEUE",$"#{id} {s.Account} S{s.Season} {plan.Reason}");
            return id;
        });
    }
    bool RepairReady(SeasonRepairTask row)=>CanRunScope("upload",row.Show)&&!IsTransferOnly()&&QuotaFor(row.Account)==null;
    public bool ProcessNextSeasonRepair(DateTimeOffset now,long? generation=null)=>RepairStep(now,null,generation);
    internal bool RepairStep(DateTimeOffset now,Action? afterCommit,long? generation=null){
        if(!MigrationTable("season_repair_queue"))return false;
        var control=Control();
        if(control.Intent!="simulation"||generation!=null&&control.Generation!=generation||!Dispatch().Upload)return false;
        var row=SeasonRepairs().FirstOrDefault(x=>x.State is ("待复查" or "回填中" or "待终核" or "延期")&&
            x.Due<=now.ToUnixTimeMilliseconds()&&RepairReady(x));
        if(row==null)return false;
        bool Current()=>Control()==control&&Dispatch().Upload&&SeasonRepairs().Contains(row)&&RepairReady(row);
        try{
            return WithCollectionPage(row.Account,()=>Atomic(()=>{
                if(!Current())return false;
                string json,proof;
                using(var cmd=Cmd("SELECT approval,fingerprint FROM season_repair_queue WHERE id=$0",row.Id))
                using(var r=cmd.ExecuteReader()){
                    if(!r.Read())return false;
                    json=r.GetString(0);proof=r.GetString(1);
                }
                var x=JsonSerializer.Deserialize<SeasonRepairInput>(json)??throw new InvalidDataException("缺少计划");
                var plan=RequireSeasonPlan(x,now);
                if(SeasonProof(x)!=proof||(x.Snapshot.Account,x.Snapshot.Show,x.Snapshot.Season,x.OldId,plan.PublicOrder.Length)
                    !=(row.Account,row.Show,row.Season,row.OldId,row.Total)||row.Verified<0||row.Verified>row.Total)
                    throw new InvalidDataException("计划与任务身份变化");
                var checkpoint=RepairRemoteStep(row,x,plan,proof,now,afterCommit);
                var state=checkpoint.Final?"回读一致":checkpoint.Count==row.Total?"待终核":"回填中";
                var note=checkpoint.Final?"合集、稿件和成员顺序已核实":
                    "已回读 AID："+string.Join(" → ",plan.PublicOrder.Take(checkpoint.Count));
                Exec("UPDATE season_repair_queue SET target=$0,state=$1,verified=$2,message=$3,retries=0,due=$4 WHERE id=$5",
                    checkpoint.Id,state,checkpoint.Count,note,now.ToUnixTimeMilliseconds(),row.Id);
                Event("SEASON_REPAIR_STEP",$"#{row.Id} {row.OldId} → {checkpoint.Id} {state} {note}");
                return true;
            }));
        }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or IOException or
            JsonException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or FormatException){
            return Atomic(()=>{
                if(!Current())return false;
                var busy=e is CollectionPageBusyException;
                var retry=(busy||e is IOException or Microsoft.Data.Sqlite.SqliteException)&&row.Retries<4;
                var seconds=5<<Math.Min(row.Retries,4);
                var message=busy?"合集页占用":e is InvalidOperationException or InvalidDataException?e.Message:"模拟平台或证据读取异常";
                message+=retry?$"，{seconds} 秒后复查":"，请人工核实";
                Exec("UPDATE season_repair_queue SET state=$0,retries=retries+1,due=$1,message=$2 WHERE id=$3",
                    retry?"延期":"待核实",retry?now.AddSeconds(seconds).ToUnixTimeMilliseconds():0,message,row.Id);
                Event("SEASON_REPAIR_HOLD",$"#{row.Id} {message}");
                return true;
            });
        }
    }
}
