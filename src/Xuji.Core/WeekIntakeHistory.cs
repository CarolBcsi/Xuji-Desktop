namespace Xuji.Core;

public sealed record WeekIntakePart(long Id,string Show,int Season,int Episode,string Provider,string FileName,
    bool Bind,string Status,string Note,long IntakeId){
    public bool Waiting=>Status is "等待" or "复检";
    public string Action=>Bind?"出片后模拟投稿":"仅准备";
}
public sealed record WeekIntakeBatch(long Id,DateTimeOffset Created,long Generation,WeekIntakePart[] Items,string Stamp){
    public string Time=>Created.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
    public int Pending=>Items.Count(i=>i.Waiting);
    public int Handed=>Items.Count(i=>i.Status=="已交接"&&i.IntakeId>0);
    public int Shows=>Items.Select(i=>i.Show).Distinct().Count();
    public int Bound=>Items.Count(i=>i.Bind);
}

public sealed partial class Store {
    void InitWeekIntake()=>Exec("""
        CREATE TABLE IF NOT EXISTS week_intake(
          id INTEGER PRIMARY KEY,created INTEGER NOT NULL,generation INTEGER NOT NULL,total INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS week_intake_member(
          inbox INTEGER PRIMARY KEY REFERENCES local_inbox(id),batch INTEGER NOT NULL REFERENCES week_intake(id));
        CREATE INDEX IF NOT EXISTS week_intake_by_batch ON week_intake_member(batch);
        """);
    void SaveWeekIntake(long generation,List<long> keys){
        Exec("INSERT INTO week_intake(created,generation,total) VALUES($0,$1,$2)",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),generation,keys.Count);
        using var last=Cmd("SELECT last_insert_rowid()");
        var id=(long)last.ExecuteScalar()!;
        foreach(var key in keys)Exec("INSERT INTO week_intake_member(inbox,batch) VALUES($0,$1)",key,id);
        Event("WEEK_INBOX",$"#{id} · 登记 {keys.Count} 集，等待本机投递");
    }

    sealed class DuplicateWeekClipException:InvalidOperationException {}
    bool RequiresWeekProof(long key,bool intake){
        if(!MigrationTable("week_intake_member"))return false;
        using var q=Cmd(intake?
            "SELECT 1 FROM week_intake_member m JOIN local_inbox i ON i.id=m.inbox WHERE i.intake_id=$0 LIMIT 1":
            "SELECT 1 FROM week_intake_member WHERE inbox=$0",key);
        return q.ExecuteScalar()!=null;
    }
    // File names may differ while the content is identical. Detect this inside
    // the existing handoff transaction. Roll back this intake, not the first one.
    void CheckWeekDuplicate(long inbox,long intake){
        if(!MigrationTable("week_intake_member"))return;
        using var q=Cmd("""
          SELECT 1 FROM week_intake_member a JOIN week_intake_member b ON b.inbox<>a.inbox
          JOIN local_inbox i ON i.id=b.inbox AND i.intake_id>0
          JOIN local_intake j ON j.id=i.intake_id
          WHERE a.inbox=$0 AND j.digest=(SELECT digest FROM local_intake WHERE id=$1) LIMIT 1
          """,inbox,intake);
        if(q.ExecuteScalar()!=null)throw new DuplicateWeekClipException();
    }
    WeekIntakeBatch[] IntakeBatches(long? only=null){
        if(!MigrationTable("week_intake"))return [];
        var inbox=Inbox().ToDictionary(x=>x.Id);
        var control=Control();
        var batches=new List<WeekIntakeBatch>();
        using var q=only==null?Cmd("SELECT id,created,generation,total FROM week_intake ORDER BY id DESC"):
            Cmd("SELECT id,created,generation,total FROM week_intake WHERE id=$0",only.Value);
        using var r=q.ExecuteReader();
        while(r.Read()){
            long id=r.GetInt64(0),generation=r.GetInt64(2);
            var created=DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1));
            var parts=new List<WeekIntakePart>();
            using var query=Cmd("SELECT inbox FROM week_intake_member WHERE batch=$0 ORDER BY inbox",id);
            using var member=query.ExecuteReader();
            while(member.Read()){
                long key=member.GetInt64(0);
                var origin=ReadRoute(key,false);
                if(!inbox.TryGetValue(key,out var item)||origin==null||item.Generation!=generation||
                   (origin.Show,origin.Season,origin.Episode)!=(item.Gap.Id,item.Gap.Season,item.Gap.Episode))
                    throw new InvalidDataException("批次与投递凭据不一致，请先核实。");
                string status=item.Status;
                if(status is "等待" or "复检"&&control!=("simulation",generation))status="已失效";
                parts.Add(new(key,origin.Show,origin.Season,origin.Episode,origin.Provider,item.Filename,item.Bind,status,item.Note,item.IntakeId));
            }
            if(parts.Count!=r.GetInt32(3)||parts.Count is <1 or >200)throw new InvalidDataException("批次成员不完整，请先核实。");
            var stamp=SweepHash(new{home=Path.GetFullPath(db.DataSource).ToUpperInvariant(),id,created,generation,currentGeneration=control.Generation,parts});
            batches.Add(new(id,created,generation,parts.ToArray(),stamp));
        }
        return batches.ToArray();
    }
    public WeekIntakeBatch[] WeekIntakeHistory(){
        WeekIntakeBatch[] result=[];
        ReadHome(()=>result=IntakeBatches());
        return result;
    }
    public int CancelWeekIntake(WeekIntakeBatch batch,CancellationToken token=default)=>Atomic(()=>{
        token.ThrowIfCancellationRequested();
        var fresh=IntakeBatches(batch.Id).SingleOrDefault();
        if(fresh==null||fresh.Stamp!=batch.Stamp||fresh.Generation!=batch.Generation||fresh.Created!=batch.Created||
           !fresh.Items.SequenceEqual(batch.Items)||fresh.Pending==0||Control()!=("simulation",fresh.Generation))
            throw new InvalidOperationException("已无可撤销项，或批次、交接进度已变化，请刷新核对。");
        foreach(var part in fresh.Items.Where(x=>x.Waiting)){
            token.ThrowIfCancellationRequested();
            if(!CancelInboxCore(part.Id))throw new InvalidOperationException("收件状态已变化，整批未撤销。");
        }
        Event("WEEK_INBOX_CANCEL",$"#{fresh.Id} · 仅撤销 {fresh.Pending} 项等待，保留已交接记录");
        token.ThrowIfCancellationRequested();
        return fresh.Pending;
    });
}
