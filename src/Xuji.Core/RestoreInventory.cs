using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record RestoreInventoryRow(string Kind,string State,long Count,string Advice,bool Review);

// A snapshot is never opened through Store: even a getter there can initialize tables.
public static class RestoreInventory {
    readonly record struct Bucket(string Code,string Label,bool Review=true);

    public static RestoreInventoryRow[] Read(string snapshot,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        using var held=new BackupCompare.Pinned(snapshot,"恢复清单",token);
        var rows=new List<RestoreInventoryRow>();
        var files=held.Snapshot.Files;
        try{
            foreach(var file in files){
                token.ThrowIfCancellationRequested();
                using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(held.Folder,file.Name),Mode=SqliteOpenMode.ReadOnly,
                    Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=2
                }.ToString());
                db.Open();
                using var stop=token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
                using var begin=db.CreateCommand();
                begin.CommandText="PRAGMA trusted_schema=OFF;PRAGMA query_only=ON;BEGIN;";
                begin.ExecuteNonQuery();
                if(file.Name=="offline.db")Main(db,file,held.Snapshot.Created,rows,token);
                else {
                    using var count=db.CreateCommand();
                    count.CommandText="SELECT count(*) FROM main.fixture_receipts";
                    var n=file.Tables.ContainsKey("fixture_receipts")?(long)count.ExecuteScalar()!:0;
                    rows.Add(new("模拟平台回执",n==0?"无回执":"已留存",n,"仅模拟平台记录，不代表线上投稿。",false));
                }
            }
        }catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        if(files.Length==1){
            var unresolved=rows.Any(r=>r.Kind=="模拟投稿"&&r.Review);
            rows.Add(new("模拟平台回执","未附平台库",0,
                unresolved?"未决投稿缺少平台副本，先核实原回执，勿重投。":"单库快照不含平台凭据。",unresolved));
        }
        held.Check();
        token.ThrowIfCancellationRequested();
        return rows.ToArray();
    }

    static void Main(SqliteConnection db,BackupFile file,DateTimeOffset created,List<RestoreInventoryRow> rows,CancellationToken token){
        // Only these constant identifiers and expressions enter SQL. Group by a bounded
        // integer so even an arbitrary status string cannot escape into the report.
        void Group(string table,string kind,string expression,string advice,params Bucket[] buckets){
            token.ThrowIfCancellationRequested();
            if(!file.Tables.TryGetValue(table,out var expected)||expected==0)return;
            using var cmd=db.CreateCommand();
            var cases=string.Join(" ",buckets.Select((b,i)=>$"WHEN $s{i} THEN {i}"));
            cmd.CommandText=$"SELECT CASE ({expression}) COLLATE BINARY {cases} ELSE -1 END,count(*) FROM main.{table} t GROUP BY 1 ORDER BY 1";
            for(int i=0;i<buckets.Length;i++)cmd.Parameters.AddWithValue("$s"+i,buckets[i].Code);
            if(expression.Contains("$gen"))cmd.Parameters.AddWithValue("$gen",file.Generation);
            if(expression.Contains("$stamp"))cmd.Parameters.AddWithValue("$stamp",created.ToUnixTimeMilliseconds());
            if(expression.Contains("$ticks"))cmd.Parameters.AddWithValue("$ticks",created.UtcTicks);
            long total=0;
            try{
                using var r=cmd.ExecuteReader();
                while(r.Read()){
                    token.ThrowIfCancellationRequested();
                    var index=r.GetInt32(0);
                    var count=r.GetInt64(1);
                    total+=count;
                    var b=index<0?new Bucket("","未知状态"):buckets[index];
                    rows.Add(new(kind,b.Label,count,index<0?"状态无法识别，请核对版本与原始备份。":
                        b.Review?advice:"仅保留快照记录，不自动执行。",b.Review));
                }
            }catch(SqliteException e)when(e.SqliteErrorCode==1&&total==0&&!token.IsCancellationRequested){
                rows.Add(new(kind,"结构待核",expected,"该版本字段不兼容，须单独核对。",true));
                return;
            }
            if(total!=expected)throw new InvalidDataException("恢复清单数量核验失败。");
        }
        var active=file.Intent=="simulation";
        rows.Add(new("运行控制",active?"离线演练":"已停止",1,"隔离还原保持停机，不继承运行意图。",active));
        Group("shows","番剧授权","""
            CASE WHEN typeof(tracking)='integer' AND typeof(download)='integer' AND typeof(upload)='integer'
              AND tracking IN (0,1) AND download IN (0,1) AND upload IN (0,1)
            THEN tracking||download||upload END
            ""","仅为库内开关。复核追踪、下载、上传授权及排除项，不能据此执行线上业务。",
            new("000","全关",false),new("010","未追踪·下载挂起"),new("100","仅追踪",false),
            new("110","追踪与下载"),new("111","三开"));
        Group("jobs","演练任务","state","仅为标签演练，隔离后保持暂停。",
            new("ready","就绪"),new("paused","已暂停",false),new("done","已结束",false));
        Group("shelf_schedule","追番计划",
            "CASE WHEN state='等待' AND (generation<>$gen OR (SELECT intent FROM control)<>'simulation') THEN '已失效' ELSE state END",
            "原计划不继承代次，重新核对星期、来源与缺集后再确认。",new("等待","等待"),new("待复核","待复核"),
            new("已失效","已失效"),new("已撤销","已撤销",false),new("已修复","已修复",false));
        Group("shelf_health","观察日报","result","记录只用于核对，须重新预检；不能恢复原计划或自动收件。",
            new("未检查","未检查",false),new("待复核","待复核"),new("无新增","无新增",false),
            new("正常更新","正常更新",false),new("已修复","已修复",false));
        Group("feed_pause","来源暂停",
            "CASE WHEN until>$ticks THEN 'later' WHEN reviewed_generation=$gen THEN 'reviewed' ELSE 'due' END",
            "必须遵守来源冷却期，原代次复核不沿用。",new("later","冷却中"),new("reviewed","原代次已复核"),new("due","待人工复核"));
        Group("offline_hold","额度暂缓","CASE WHEN due>$stamp THEN 'later' ELSE 'due' END",
            "到期不等于已解除；先核对明确拒绝凭据。",new("later","未到期"),new("due","到期待核"));
        Group("revision_queue","修订队列","state","核对前一稿、目标版本和回执；不得自动重投。",
            new("已确认","已确认"),new("待补源","待补源"),new("待回查","待回查"),new("需人工核实","需人工核实"),
            new("需重新预览","需重新预览"),new("已撤销","已撤销",false),new("已取消","已取消",false),new("回读一致","回读一致",false));
        Group("mirror_queue","离线镜像",
            "CASE WHEN state IN ('等待','传输中','退避') AND generation<>$gen THEN '已失效' ELSE state END",
            "重新核准本机镜像、轨道、断点及尾段。",new("等待","等待"),new("传输中","传输中"),new("退避","退避"),
            new("待复核","待复核"),new("已失效","已失效"),new("已撤销","已撤销",false),new("已交接","已交接",false));
        Group("local_inbox","本地收件",
            "CASE WHEN state IN ('等待','复检') AND generation<>$gen THEN '已失效' ELSE state END",
            "复查档案、缺集依据与原件稳定性。",new("等待","等待"),new("复检","复检"),new("待核实","待核实"),
            new("已失效","已失效"),new("已交接","已交接",false),new("已取消","已取消",false),new("已关闭","已关闭",false));
        Group("local_intake","在途接收","state","核对原件、接收断点与指纹，勿重复入队。",
            new("queued","排队中"),new("copying","复制中"),new("retry","待重试"),new("review","待复核"),new("ready","已接收",false));
        Group("render_jobs","出片","state","复查输入、尾段、输出位置及成片证据；备份不含媒体。",
            new("queued","排队中"),new("running","处理中"),new("needs_review","待复核"),new("cancelled","已取消",false),
            new("completed","已完成",false));
        Group("sample_transfer","模拟传输","state","复核分块和成片指纹，传完不代表已投稿。",
            new("传输中","传输中"),new("已中断","已中断"),new("校验失败","校验失败"),
            new("已传完","已传完",false),new("审核剔除","审核剔除",false));
        // Mirror the accepted-and-still-open predicate used by Store.PendingReceipts.
        var submit=file.Tables.ContainsKey("sample_delivery")?"""
            CASE WHEN t.state='accepted' AND t.account='xuji-offline-media' AND EXISTS(
                SELECT 1 FROM main.sample_delivery d WHERE d.show_id=t.show_id AND d.season=t.season
                AND d.episode=t.episode AND d.digest=t.version AND d.result='')
            THEN 'pending_read' WHEN t.state<>'pending_read' THEN t.state END
            """:"CASE WHEN state<>'pending_read' THEN state END";
        Group("offline_submissions","模拟投稿",submit,"核对原尝试、唯一回执和额度。未决先回账或回读，禁止重投。",
            new("intent","意图未决"),new("unknown","结果未知"),new("pending_read","待回读"),
            new("throttled","限额暂缓"),new("retry_ready","已解除限额待核"),
            new("accepted","已受理",false),new("rejected","已拒绝",false));
        Group("sample_delivery","交付结果","result","对照成片证据与原始回执，未完结不等于未投稿。",
            new("","未完结"),new("回读一致","回读一致",false),new("审核剔除","审核剔除",false),new("成片证据不符","成片证据不符"));
        Group("recovery_schedule","回账计划","CASE WHEN next_check>$stamp THEN 'later' ELSE 'due' END",
            "仅为回账调度记录，不另计投稿。",new("later","快照时退避"),new("due","快照时到期"));
        Group("receipt_recheck","回读计划","CASE WHEN due>$stamp THEN 'later' ELSE 'due' END",
            "仅为回读调度记录，不另计投稿。",new("later","快照时退避"),new("due","快照时到期"));
        Group("migration_history","迁移历史","state","核对旧历史，不凭历史标记推断成功。",
            new("待核实","待核实"),new("仅留档","仅留档",false));
        Group("migration_exclusion","迁移排除","CAST(cleared AS TEXT)","人工复核前继续排除。",
            new("0","排除中"),new("1","已解除",false));
        Group("migration_ledger","迁移凭据","CAST(orphan AS TEXT)","核对孤儿凭据与独立复核记录，不自动归并。",
            new("1","孤儿凭据"),new("0","普通凭据",false));
        Group("leases","租约","""
            CASE WHEN typeof(generation)<>'integer' OR generation NOT BETWEEN 1 AND $gen
              OR typeof(expires)<>'integer' OR expires NOT BETWEEN 0 AND 253402300799999 THEN NULL
              WHEN generation<>$gen THEN 'old' WHEN expires<=$stamp THEN 'expired' ELSE 'active' END
            ""","核实原占用进程已停，不沿用租约。",
            new("old","旧代次",false),new("expired","快照时已到期",false),new("active","快照时未到期"));
    }
}
