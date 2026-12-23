using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;
public sealed record ShelfSchedule(long Id,SourceCandidate Hit,string File,string Line,int Offset,
    int Weekday,int Hour,int Minute,long Generation,string State,string Note,DateTimeOffset? Last,DateTimeOffset? Next);

public sealed partial class Store {
    internal const string TrackingTrigger="CREATE TRIGGER shelf_tracking_revoked AFTER UPDATE OF tracking ON shows "+
        "WHEN OLD.tracking<>0 AND NEW.tracking=0 BEGIN UPDATE shelf_schedule SET state='已失效',note='已关闭追踪，请重新确认。' WHERE show=NEW.id AND state='等待'; END";
    void InitShelfWatch()=>Exec("""
        CREATE TABLE IF NOT EXISTS shelf_map(
            revision TEXT PRIMARY KEY,work TEXT NOT NULL,line TEXT NOT NULL,shift INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS shelf_schedule(
            id INTEGER PRIMARY KEY,provider TEXT NOT NULL,show TEXT NOT NULL,season INTEGER NOT NULL,
            hit TEXT NOT NULL,file TEXT NOT NULL,line TEXT NOT NULL,shift INTEGER NOT NULL,
            weekday INTEGER NOT NULL,hour INTEGER NOT NULL,minute INTEGER NOT NULL,generation INTEGER NOT NULL,
            state TEXT NOT NULL,note TEXT NOT NULL,last INTEGER,baseline TEXT NOT NULL,subject INTEGER NOT NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS shelf_one_schedule
            ON shelf_schedule(provider,show,season,generation) WHERE state='等待';
        """+TrackingTrigger.Replace("CREATE TRIGGER ","CREATE TRIGGER IF NOT EXISTS "));
    public static EpisodePack DecodeEpisodeSnapshot(SourceCandidate hit,string raw){
        if(System.Text.Encoding.UTF8.GetByteCount(raw)>4*1024*1024)throw new InvalidDataException("分集快照超过 4 MiB。");
        try{
            using var doc=JsonDocument.Parse(raw.TrimStart('\uFEFF'));
            var obj=doc.RootElement;
            if(obj.ValueKind==JsonValueKind.Object){
                if(hit.Source=="AniCh"&&obj.TryGetProperty("id",out _))return AniChSnapshots.Detail(hit,raw);
                if(hit.Source.StartsWith("AF",StringComparison.Ordinal)&&obj.TryGetProperty("payload",out _))return FlowDetails.Parse(hit,raw);
            }
        }catch(JsonException ex){throw new InvalidDataException("分集快照格式不完整。",ex);}
        return EpisodePack.Parse(raw);
    }
    static FeedReport ReadPack(SourceCandidate hit,string file,string line,int offset,CancellationToken token){
        var raw=ShelfFiles.ReadSnapshot(Path.GetDirectoryName(file)??"",Path.GetFileName(file),token);
        token.ThrowIfCancellationRequested();
        return DecodeEpisodeSnapshot(hit,raw).Select(hit,line,offset);
    }
    void CurrentChoice(SourceCandidate hit){
        if(!hit.Bound||hit.Verdict is not ("精确" or "待确认")||!SourceCandidates(hit.Show,hit.Season).Contains(hit))
            throw new InvalidOperationException("所选番剧、季度或来源已变化，请重新核对。");
        if(FeedPauses().Any(p=>p.Source==hit.Source)||IsReviewBlocked(hit.Show))
            throw new InvalidOperationException("来源暂停或番剧待复核。");
    }
    public FeedReport PreviewPack(SourceCandidate hit,string file,string line,int offset){
        CurrentChoice(hit);
        return ReadPack(hit,file,line,offset,default);
    }
    public static string PackDigest(FeedReport report)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
        report.Title,report.Reason,Rows=report.Entries.Select(e=>new{e.Source,e.Show,e.Season,e.Episode})
    })));
    static void SamePreview(FeedReport report,string expected){
        if(PackDigest(report)!=expected)throw new InvalidOperationException("分集或线路已变化，请刷新预览。");
    }
    (string Revision,int[] Episodes) CurrentPack(SourceCandidate hit){
        using var q=Cmd("SELECT revision,episodes FROM source_page WHERE provider=$0 AND show=$1 AND season=$2 AND chosen=$3",
            hit.Source,hit.Show,hit.Season,hit.Link);
        using var r=q.ExecuteReader();
        if(!r.Read())throw new InvalidOperationException("作品选择已失效");
        return (r.GetString(0),JsonSerializer.Deserialize<int[]>(r.GetString(1))!);
    }
    (string Work,string Line,int Shift)? PackLine(string revision){
        if(!revision.StartsWith("map:",StringComparison.Ordinal)||!MigrationTable("shelf_map"))return null;
        using var q=Cmd("SELECT work,line,shift FROM shelf_map WHERE revision=$0",revision);
        using var r=q.ExecuteReader();
        return r.Read()?(r.GetString(0),r.GetString(1),r.GetInt32(2)):null;
    }
    FeedReport SavePack(SourceCandidate hit,string line,int offset,FeedReport report,bool scheduled,int? repairAdded=null){
        PlaybackLineBlocklist.Check(hit.Source,line);
        var old=CurrentPack(hit);
        var mapping=PackLine(old.Revision);
        var next=report.Entries.Select(e=>e.Episode).ToArray();
        bool same=mapping is {} m&&m==(hit.Link,line,offset);
        bool replacingBlocked=mapping is {} blocked&&blocked.Work==hit.Link&&blocked.Shift==offset&&PlaybackLineBlocklist.Listed(hit.Source,blocked.Line);
        if(scheduled&&old.Episodes.Length>0&&((!same&&!replacingBlocked)||old.Episodes.Except(next).Any()))
            throw new InvalidOperationException("已有线路、偏移或集数发生变化，请先停止并人工核对。");
        // Appending episodes on the same mapping must not invalidate already approved arrivals.
        var rev=same&&!old.Episodes.Except(next).Any()?old.Revision:"map:"+Guid.NewGuid().ToString("N");
        if(rev!=old.Revision)
            Exec("INSERT INTO shelf_map VALUES($0,$1,$2,$3)",rev,hit.Link,line,offset);
        Exec("UPDATE source_page SET revision=$0,episodes=$1 WHERE provider=$2 AND show=$3 AND season=$4",
            rev,JsonSerializer.Serialize(next),hit.Source,hit.Show,hit.Season);
        int added=repairAdded??(same?next.Except(old.Episodes).Count():next.Length);
        Event("SHELF_MAP",$"{hit.Source} · {hit.Show} S{hit.Season} · {line} · {next.Length} 集，新映射 {added} 集");
        return report with{Added=added};
    }
    public FeedReport ApplyPack(SourceCandidate hit,string file,string line,int offset,string expectedDigest,long? expectedGeneration=null){
        var start=Control();ShelfStopped();
        var report=PreviewPack(hit,file,line,offset);SamePreview(report,expectedDigest);
        return Atomic(()=>{
            ShelfStopped();
            if(Control()!=start||expectedGeneration is {} g&&start.Generation!=g)
                throw new InvalidOperationException("停机代次已变化，请重新预览。");
            CurrentChoice(hit);InitShelfWatch();
            return SavePack(hit,line,offset,report,false);
        });
    }
    int CheckPlan(SourceCandidate hit,int weekday,long generation){
        if(Control()!=("simulation",generation)||!Dispatch().Receive||!CanRunScope("preparation",hit.Show)||
            !ShelfShow(hit.Show,hit.Season).Tracking)
            throw new InvalidOperationException("需要当前代次的离线接收、追踪和准备权限。");
        CurrentChoice(hit);
        var pin=PinnedSource(hit.Show,hit.Season);
        if(pin!=""&&pin!=hit.Source)throw new InvalidOperationException("本季已固定其他来源。");
        int subject=BangumiFor(hit.Show)??0;
        if(weekday!=0&&(subject==0||!BangumiEntries().Any(x=>x.Id==subject&&x.Weekday==weekday)))
            throw new InvalidOperationException("更新日与关联的 Bangumi 名单不符。");
        return subject;
    }
    public long ArmShelf(SourceCandidate hit,string file,string line,int offset,int weekday,int hour,int minute,long generation,string expectedDigest){
        UpdateWindow.Next(DateTimeOffset.UtcNow,weekday,hour,minute);
        CheckPlan(hit,weekday,generation);
        var report=ReadPack(hit,file,line,offset,default);SamePreview(report,expectedDigest);
        return Atomic(()=>ArmPlan(hit,file,line,offset,weekday,hour,minute,generation,report));
    }
    long ArmPlan(SourceCandidate hit,string file,string line,int offset,int weekday,int hour,int minute,long generation,FeedReport report){
            int subject=CheckPlan(hit,weekday,generation);InitShelfWatch();
            var old=CurrentPack(hit);
            if(old.Episodes.Length!=0&&(PackLine(old.Revision)!=(hit.Link,line,offset)||old.Episodes.Except(report.Entries.Select(x=>x.Episode)).Any()))
                throw new InvalidOperationException("请先全部停止，并手动确认线路切换或集数减少。");
            using var exists=Cmd("SELECT 1 FROM shelf_schedule WHERE provider=$0 AND show=$1 AND season=$2 AND generation=$3 AND state='等待'",
                hit.Source,hit.Show,hit.Season,generation);
            if(exists.ExecuteScalar()!=null)throw new InvalidOperationException("该来源已有计划，请先撤销。");
            Exec("""
                INSERT INTO shelf_schedule(provider,show,season,hit,file,line,shift,weekday,hour,minute,generation,state,note,baseline,subject)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,'等待','等待本机观察',$11,$12)
                """,hit.Source,hit.Show,hit.Season,JsonSerializer.Serialize(hit),file,line,offset,weekday,hour,minute,generation,
                JsonSerializer.Serialize(report.Entries.Select(x=>x.Episode)),subject);
            using var id=Cmd("SELECT last_insert_rowid()");long key=(long)id.ExecuteScalar()!;
            HealthCheckpoint(key,"未检查",DateTimeOffset.UtcNow,report.Entries.Select(x=>x.Episode).ToArray(),[]);
            Event("SHELF_ARM",$"#{key} · {hit.Show} · {hit.Source} · 上海 {hour:00}:{minute:00}");
            return key;
    }
    public ShelfSchedule[] ShelfSchedules()=>ReadPlans(DateTimeOffset.UtcNow,false);
    ShelfSchedule[] ReadPlans(DateTimeOffset now,bool activeOnly){
        if(!MigrationTable("shelf_schedule"))return [];
        var state=Control();
        var list=new List<ShelfSchedule>();
        using var q=Cmd("SELECT * FROM shelf_schedule "+(activeOnly?"WHERE generation=$0 AND state='等待' ORDER BY id":"WHERE generation<=$0 ORDER BY id DESC"),state.Generation);
        using var r=q.ExecuteReader();
        while(r.Read()){
            var generation=r.GetInt64(11);string status=r.GetString(12);
            int weekday=r.GetInt32(8),hour=r.GetInt32(9),minute=r.GetInt32(10);
            DateTimeOffset? last=r.IsDBNull(14)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(14)).ToOffset(TimeSpan.FromHours(8));
            bool expired=status=="等待"&&state!=("simulation",generation);
            if(expired)status="已失效";
            var due=UpdateWindow.Due(now,last,weekday,hour,minute);
            if(activeOnly&&due==null)continue;
            var hit=JsonSerializer.Deserialize<SourceCandidate>(r.GetString(4))!;
            list.Add(new(r.GetInt64(0),hit,r.GetString(5),r.GetString(6),r.GetInt32(7),weekday,hour,minute,generation,status,
                expired?"队列代次已变化，请重新确认。":r.GetString(13),last,
                status=="等待"?due??UpdateWindow.Next(last>now?last.Value:now,weekday,hour,minute):null));
        }
        return list.ToArray();
    }
    public bool CancelShelf(long id)=>Atomic(()=>CancelShelfCore(id));
    bool CancelShelfCore(long id){
        if(!MigrationTable("shelf_schedule"))return false;
        using var q=Cmd("UPDATE shelf_schedule SET state='已撤销',note='用户撤销，保留映射' WHERE id=$0 AND state='等待' AND generation=(SELECT generation FROM control WHERE intent='simulation')",id);
        if(q.ExecuteNonQuery()!=1)return false;
        Event("SHELF_CANCEL","#"+id);return true;
    }
    public bool PollShelf(DateTimeOffset now,long generation,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(Control()!=("simulation",generation)||!Dispatch().Receive)return false;
        var plan=ReadPlans(now,true).FirstOrDefault(p=>CanRunScope("preparation",p.Hit.Show));
        if(plan==null||plan.Generation!=generation)return false;
        bool Current(){
            if(Control()!=("simulation",generation)||!Dispatch().Receive||!CanRunScope("preparation",plan.Hit.Show))return false;
            using var q=Cmd("SELECT last FROM shelf_schedule WHERE id=$0 AND generation=$1 AND state='等待'",plan.Id,generation);
            using var r=q.ExecuteReader();
            return r.Read()&&(r.IsDBNull(0)?plan.Last==null:r.GetInt64(0)==plan.Last?.ToUnixTimeMilliseconds());
        }
        void Complete(string status,string note){
            Exec("UPDATE shelf_schedule SET state=$0,note=$1,last=$2 WHERE id=$3",status,note,plan.Next!.Value.ToUnixTimeMilliseconds(),plan.Id);
            Event("SHELF_POLL","#"+plan.Id+" · "+note);
        }
        try{
            if(!Current())return false;
            int subject=CheckPlan(plan.Hit,plan.Weekday,generation);
            var report=ReadPack(plan.Hit,plan.File,plan.Line,plan.Offset,token);
            token.ThrowIfCancellationRequested();
            return Atomic(()=>{
                if(!Current())return false;
                if(subject!=CheckPlan(plan.Hit,plan.Weekday,generation))throw new InvalidOperationException();
                using(var q=Cmd("SELECT baseline,subject FROM shelf_schedule WHERE id=$0",plan.Id))
                using(var r=q.ExecuteReader()){
                    if(!r.Read()||r.GetInt32(1)!=subject||
                        JsonSerializer.Deserialize<int[]>(r.GetString(0))!.Except(report.Entries.Select(x=>x.Episode)).Any())
                        throw new InvalidDataException("更新表身份变化或缺集");
                }
                // A preview may already contain more episodes than the last applied mapping.
                // Its baseline must not be counted again as new when the first poll runs.
                int[]? previous=null;
                if(MigrationTable("shelf_health")){
                    using var q=Cmd("SELECT episodes FROM shelf_health WHERE plan=$0 AND trusted IS NOT NULL",plan.Id);
                    if(q.ExecuteScalar() is string json)previous=JsonSerializer.Deserialize<int[]>(json);
                }
                previous??=CurrentPack(plan.Hit).Episodes;
                var result=SavePack(plan.Hit,plan.Line,plan.Offset,report,true);
                var episodes=report.Entries.Select(x=>x.Episode).ToArray();
                var added=episodes.Except(previous).ToArray();
                HealthCheckpoint(plan.Id,added.Length>0?"正常更新":"无新增",now,episodes,added);
                token.ThrowIfCancellationRequested();
                Complete("等待",$"本机观察 {result.Entries.Length} 集，新增 {added.Length} 集。");
                return true;
            });
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or JsonException){
            token.ThrowIfCancellationRequested();
            return Atomic(()=>{
                if(!Current())return false;
                // Invalidate the affected choice only. Never switch a failed update into a new download.
                Exec("UPDATE source_page SET episodes='[]',revision='' WHERE provider=$0 AND show=$1 AND season=$2 AND chosen=$3",
                    plan.Hit.Source,plan.Hit.Show,plan.Hit.Season,plan.Hit.Link);
                HealthCheckpoint(plan.Id,"待复核",now,null,[],plan);
                Complete("待复核",ex is IOException or UnauthorizedAccessException?"快照无法读取，检查文件后重新预览。":
                    "作品、线路、权限或分集变化，已暂停，请核对快照并重新预览。");
                return true;
            });
        }
    }
}
