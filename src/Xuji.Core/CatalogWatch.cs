using System.Text.Json;

namespace Xuji.Core;

public sealed record CatalogWatch(long Id,string Site,string Folder,int Interval,long Generation,string State,
    string Note,int Failures,DateTimeOffset? LastGood,DateTimeOffset? LastAttempt,DateTimeOffset? Due,bool Active);

public sealed partial class Store {
    sealed record CatalogClaim(long Id,string Site,string Folder,int Interval,long Generation,int Failures,
        string Fingerprint,long Revision,long NextMain);
    void InitCatalogWatches()=>Exec("""
        CREATE TABLE IF NOT EXISTS catalog_watch(
            id INTEGER PRIMARY KEY,site TEXT NOT NULL,folder TEXT NOT NULL,interval_seconds INTEGER NOT NULL,
            generation INTEGER NOT NULL,active INTEGER NOT NULL DEFAULT 1,state TEXT NOT NULL,note TEXT NOT NULL,
            failures INTEGER NOT NULL DEFAULT 0,last_good INTEGER NOT NULL DEFAULT 0,last_attempt INTEGER NOT NULL DEFAULT 0,
            due INTEGER NOT NULL,revision INTEGER NOT NULL DEFAULT 0,fingerprint TEXT NOT NULL DEFAULT '',
            earliest INTEGER NOT NULL DEFAULT 0,next_main INTEGER NOT NULL DEFAULT 0,fast_tag TEXT NOT NULL DEFAULT '');
        CREATE UNIQUE INDEX IF NOT EXISTS catalog_one_active ON catalog_watch(site COLLATE NOCASE) WHERE active=1;
        CREATE INDEX IF NOT EXISTS catalog_next ON catalog_watch(active,generation,due);
        """);
    bool CatalogAllowed()=>Control().Intent=="simulation"&&Dispatch().Receive&&
        !Pauses().Any(p=>p.Scope=="preparation"&&p.Paused);
    static DateTimeOffset? CatalogTime(long ms)=>ms<=0?null:DateTimeOffset.FromUnixTimeMilliseconds(ms);
    public List<CatalogWatch> CatalogWatches(){
        InitCatalogWatches();
        var state=Control();
        using var cmd=Cmd("""
            SELECT id,site,folder,interval_seconds,generation,state,note,failures,last_good,last_attempt,due,active
              FROM catalog_watch ORDER BY id DESC
            """);
        using var r=cmd.ExecuteReader();
        var list=new List<CatalogWatch>();
        while(r.Read()){
            bool expired=r.GetBoolean(11)&&(state.Generation!=r.GetInt64(4)||state.Intent!="simulation");
            var active=r.GetBoolean(11)&&!expired;
            list.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt64(4),
                expired?"已失效":r.GetString(5),expired?"原队列已停止，须重新确认监测。":r.GetString(6),r.GetInt32(7),
                CatalogTime(r.GetInt64(8)),CatalogTime(r.GetInt64(9)),active?CatalogTime(r.GetInt64(10)):null,active));
        }
        return list;
    }
    public CatalogWatch WatchCatalog(string folder,string site,int intervalSeconds,long? expectedGeneration=null){
        if(!StableId(site)||intervalSeconds is <10 or >3600)
            throw new ArgumentException("站点代号限 1 至 64 个英文字母或数字；间隔为 10 至 3600 秒。");
        folder=CatalogProbe.Folder(folder);
        InitCatalogWatches();
        return Atomic(()=>{
            if(!CatalogAllowed())throw new InvalidOperationException("请先启动允许准备的离线队列，并解除准备暂停。");
            var gen=Control().Generation;
            if(expectedGeneration.HasValue&&expectedGeneration.Value!=gen)throw new InvalidOperationException("队列已经重新启动，须再次确认。");
            Exec("UPDATE catalog_watch SET active=0,state='已失效',note='原队列已停止，须重新确认监测。' WHERE active=1 AND generation<>$0",gen);
            using var count=Cmd("SELECT COUNT(*) FROM catalog_watch WHERE active=1");
            if((long)count.ExecuteScalar()!>=32)throw new InvalidOperationException("最多同时监测 32 个目录。");
            using var dup=Cmd("SELECT 1 FROM catalog_watch WHERE active=1 AND (site=$0 COLLATE NOCASE OR folder=$1 COLLATE NOCASE)",site,folder);
            if(dup.ExecuteScalar()!=null)throw new InvalidOperationException("该站点或目录已有监测，请先停止原记录。");
            var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Exec("""
                INSERT INTO catalog_watch(site,folder,interval_seconds,generation,state,note,due)
                VALUES($0,$1,$2,$3,'等待','已登记，仅在离线队列中读取本机目录。',$4)
                """,site,folder,intervalSeconds,gen,now);
            using var last=Cmd("SELECT last_insert_rowid()");
            long id=(long)last.ExecuteScalar()!;
            Event("CATALOG_WATCH",$"{id} · {site} · {intervalSeconds} 秒");
            return new CatalogWatch(id,site,folder,intervalSeconds,gen,"等待","已登记，仅在离线队列中读取本机目录。",0,null,null,CatalogTime(now),true);
        });
    }
    public bool StopCatalog(long id){
        InitCatalogWatches();
        return Atomic(()=>{
            using var cmd=Cmd("""
                UPDATE catalog_watch SET active=0,state='已停止',due=0,note='已停止；保留历史和差集。',revision=revision+1
                WHERE id=$0 AND active=1 AND generation=(SELECT generation FROM control WHERE intent='simulation')
                """,id);
            if(cmd.ExecuteNonQuery()!=1)return false;
            Event("CATALOG_STOP",id.ToString());return true;
        });
    }
    public bool RetryCatalog(long id){
        InitCatalogWatches();
        return Atomic(()=>{
            if(!CatalogAllowed())return false;
            var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var cmd=Cmd("""
                UPDATE catalog_watch SET state='等待',due=$1,note='已请求重新核对本机目录。',revision=revision+1,failures=0,next_main=0
                WHERE id=$0 AND active=1 AND state NOT IN ('读取中','等待') AND earliest<=$1
                  AND generation=(SELECT generation FROM control)
                """,id,now);
            if(cmd.ExecuteNonQuery()!=1)return false;
            Event("CATALOG_RETRY",id.ToString());return true;
        });
    }
    CatalogClaim? ClaimCatalog(DateTimeOffset now,long? expectedGeneration){
        if(!CatalogAllowed())return null;
        InitCatalogWatches();
        var gen=Control().Generation;
        if(expectedGeneration!=null&&gen!=expectedGeneration)return null;
        long ms=now.ToUnixTimeMilliseconds();
        using var cmd=Cmd("""
            SELECT id,site,folder,interval_seconds,failures,fingerprint,revision,next_main FROM catalog_watch
             WHERE active=1 AND generation=$0 AND due>0 AND due<=$1 AND earliest<=$1 ORDER BY due,id LIMIT 1
            """,gen,ms);
        CatalogClaim claim;
        using(var r=cmd.ExecuteReader()){
            if(!r.Read())return null;
            claim=new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt32(3),gen,r.GetInt32(4),r.GetString(5),r.GetInt64(6)+1,r.GetInt64(7));
        }
        // Two workers may see the same due row. Only the CAS winner can read and publish.
        return Atomic(()=>{
            if(!CatalogAllowed()||Control().Generation!=gen)return null;
            using var update=Cmd("""
                UPDATE catalog_watch SET state='读取中',note='正在读取快照与详情。',revision=$1,last_attempt=$2,due=$3
                 WHERE id=$0 AND active=1 AND revision=$1-1
                """,claim.Id,claim.Revision,ms,now.AddMinutes(2).ToUnixTimeMilliseconds());
            return update.ExecuteNonQuery()==1?claim:null;
        });
    }
    bool OwnCatalog(CatalogClaim claim){
        using var guard=Cmd("SELECT 1 FROM catalog_watch WHERE id=$0 AND active=1 AND revision=$1 AND state='读取中'",claim.Id,claim.Revision);
        return guard.ExecuteScalar()!=null&&Control()==("simulation",claim.Generation);
    }
    void CatalogFailure(CatalogClaim claim,DateTimeOffset now,string note,bool partial=false,DateTimeOffset? hold=null){
        int failures=claim.Failures+1;
        bool pause=failures>=3||hold!=null;
        string state=pause?"已暂停":partial?"部分失败":"退避";
        long due=pause?0:now.AddSeconds(Math.Min(3600,claim.Interval*(1<<failures))).ToUnixTimeMilliseconds();
        if(pause)note+=" 请修正后手动重试。";
        Exec("""
            UPDATE catalog_watch SET state=$1,note=$2,failures=$3,due=$4,earliest=$5,fingerprint='',fast_tag='',next_main=0 WHERE id=$0
            """,claim.Id,state,note,failures,due,hold?.ToUnixTimeMilliseconds()??0);
        Event("CATALOG_HOLD",$"{claim.Id} · {claim.Site} · {state} · {note}");
    }
    public bool PollCatalog(CancellationToken token,long? expectedGeneration=null)=>PollCatalogAt(DateTimeOffset.UtcNow,CatalogProbe.Read,token,expectedGeneration);
    internal bool PollCatalogAt(DateTimeOffset now,Func<string,string,DateTimeOffset,CancellationToken,CatalogSnapshot> read,CancellationToken token=default,long? expectedGeneration=null){
        token.ThrowIfCancellationRequested();
        var claim=ClaimCatalog(now,expectedGeneration);
        if(claim==null)return false;
        bool fastOnly=claim.NextMain>now.ToUnixTimeMilliseconds()&&claim.Failures==0;
        try{

            var snapshot=fastOnly?CatalogProbe.ReadScheduled(claim.Folder,claim.Site,now,token,true):read(claim.Folder,claim.Site,now,token);
            token.ThrowIfCancellationRequested();
            if(snapshot.Main.Site!=claim.Site||(snapshot.Main.Lane!="main"&&!(fastOnly&&snapshot.Main.Lane=="today"))||
               snapshot.Today is {} t&&(t.Site!=claim.Site||t.Lane!="today"||t.Captured!=snapshot.Main.Captured))
                throw new InvalidDataException("目录来源与登记不符。");
            return Atomic(()=>{
                if(!OwnCatalog(claim))return false;
                token.ThrowIfCancellationRequested();
                if(!CatalogAllowed()){
                    Exec("UPDATE catalog_watch SET state='等待',note='等待解除准备暂停。',due=$1 WHERE id=$0",claim.Id,now.ToUnixTimeMilliseconds());
                    return false;
                }
                var main=snapshot.Main;
                InitDiscovery();
                using var latest=Cmd("SELECT stamp FROM discovery_site WHERE site=$0",claim.Site);
                if(latest.ExecuteScalar() is long last&&last>main.Captured.ToUnixTimeMilliseconds()){
                    IgnoredRound(main,now,main.Entries.DistinctBy(x=>(x.Id,x.Season)).Count(),"较早快照");
                    CatalogFailure(claim,now,"已有更新的详情，不用较早快照覆盖。");return true;
                }
                if(main.Lane=="today"){
                    using var previous=Cmd("SELECT fast_tag FROM catalog_watch WHERE id=$0",claim.Id);
                    bool changed=previous.ExecuteScalar() as string!=snapshot.Fingerprint;
                    if(changed&&main.Entries.Length>0){
                        var slice=RecordScanInside(main,now,token);
                        if(slice.Valid!=slice.Total){
                            CatalogFailure(claim,now,slice.Summary,true);return true;
                        }
                    }else RecordUnchangedScan(main,now,token);
                    Exec("""
                        UPDATE catalog_watch SET state=$1,note=$2,due=$3,fast_tag=$4 WHERE id=$0
                        """,claim.Id,changed?"已更新":"无变化",$"当日快线 {main.Entries.Length} 项；未覆盖其他日期和主线成功时间。",
                        Math.Min(claim.NextMain,now.AddSeconds(120).ToUnixTimeMilliseconds()),snapshot.Fingerprint);
                    return true;
                }
                string state="无变化",note="内容未变，未重复入队或延长可信时间。";
                using var conflict=Cmd("SELECT 1 FROM discovery WHERE site=$0 AND seen=$1 AND status<>'可信' LIMIT 1",claim.Site,main.Captured.ToUnixTimeMilliseconds());
                if(snapshot.Fingerprint!=claim.Fingerprint||conflict.ExecuteScalar()!=null){
                    var report=RecordScanInside(main,now,token);
                    if(report.Total==0||main.Days.Length!=7)
                        Exec("UPDATE discovery SET status='目录待核' WHERE site=$0 AND status='可信'",claim.Site);
                    if(main.BlockReason!=null||report.Total==0||report.Valid!=report.Total||main.Days.Length!=7){
                        CatalogFailure(claim,now,report.Summary,true,main.BlockReason==null?null:main.RetryAt);
                        return true;
                    }
                    var count=0;
                    if(snapshot.Today is {Entries.Length:>0} fast){
                        var today=RecordScanInside(fast,now,token);
                        if(today.Valid!=today.Total)throw new InvalidDataException("快线与主线不一致。");
                        count=today.Valid;
                    }
                    note=$"全站 {report.Valid} 项，当日 {count} 项。新番默认不授权，未触发下载。";state="已更新";
                    Event("CATALOG_APPLIED",$"{claim.Id} · {claim.Site} · {note}");
                }else RecordUnchangedScan(main,now,token);
                token.ThrowIfCancellationRequested();
                Exec("""
                    UPDATE catalog_watch SET state=$1,note=$2,failures=0,last_good=$3,due=$4,fingerprint=$5,earliest=0,next_main=$6,fast_tag='' WHERE id=$0
                    """,claim.Id,state,note,main.Captured.ToUnixTimeMilliseconds(),now.AddSeconds(Math.Min(120,claim.Interval)).ToUnixTimeMilliseconds(),snapshot.Fingerprint,now.AddSeconds(claim.Interval).ToUnixTimeMilliseconds());
                return true;
            });
        }catch(OperationCanceledException){
            Atomic(()=>{
                if(OwnCatalog(claim))Exec("UPDATE catalog_watch SET state='等待',note='读取已取消。',due=$1 WHERE id=$0",claim.Id,now.AddSeconds(claim.Interval).ToUnixTimeMilliseconds());
                return true;
            });
            throw;
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or JsonException or FormatException or OverflowException){
            return Atomic(()=>{
                if(!OwnCatalog(claim))return false;
                var message=e switch{
                    JsonException=>"JSON 无法解析，请核实格式与编码。",
                    InvalidDataException=>"目录索引、站点、时间或详情不合要求；保留上次可信记录。",
                    IOException=>"文件尚未就绪或发生变化；保留上次可信记录。",
                    _=>"目录读取失败，请核对本机路径、格式及权限。"
                };
                InitDiscovery();
                // Unknown evidence is not a positive check. Do not let previously trusted
                // gaps keep accepting work after the index becomes unreadable.
                Exec("UPDATE discovery SET status='目录待核' WHERE site=$0 AND status='可信'",claim.Site);
                RecordReadError(claim.Site,fastOnly?"today":"main",now,message);
                CatalogFailure(claim,now,message);return true;
            });
        }
    }
}
