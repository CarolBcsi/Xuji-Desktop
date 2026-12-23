using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RestoreInventoryTests {
    public static Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"inventory-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Path.Combine(root,"sample.db");
        var copies=Path.Combine(root,"copies");
        static bool Has(RestoreInventoryRow[] rows,string kind,string state,long count,bool review)=>
            rows.Any(r=>r.Kind==kind&&r.State==state&&r.Count==count&&r.Review==review&&r.Advice.Length>0);
        static bool Refused(string folder){
            try{RestoreInventory.Read(folder);return false;}
            catch(Exception e)when(e is InvalidDataException or IOException or SqliteException){return true;}
        }
        static string[] Files(string folder)=>Directory.GetFiles(folder).Order()
            .Select(f=>Path.GetFileName(f)+":"+MediaEngine.Hash(f)).ToArray();
        using(var live=new Store(source)){
            live.EnsureMediaFixture();
            var early=OfflineBackup.Create(source,copies);
            var sparse=RestoreInventory.Read(early.Directory);
            check(Has(sparse,"运行控制","已停止",1,false)&&Has(sparse,"番剧授权","追踪与下载",1,true)
                &&Has(sparse,"模拟平台回执","未附平台库",0,false),"inventory: early schema without optional queues or platform");
            live.StartDrill();live.SeedDrill();
            var lease=live.TryAcquireLease("PRIVATE-resource","PRIVATE-owner",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(20));
            check(lease!=null,"inventory: acquire synthetic fixture lease");
        }
        // Minimal versions of optional tables. No source media, backend or worker is opened.
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=source,Pooling=false}.ToString())){
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE shelf_schedule(state TEXT,generation INTEGER);
                INSERT INTO shelf_schedule SELECT '等待',generation FROM control;
                CREATE TABLE feed_pause(until INTEGER,reviewed_generation INTEGER);
                INSERT INTO feed_pause SELECT 0,generation FROM control;
                INSERT INTO feed_pause VALUES(3155378975999999999,-1);
                CREATE TABLE revision_queue(state TEXT);
                INSERT INTO revision_queue VALUES('待回查'),('已撤销');
                CREATE TABLE offline_hold(due INTEGER);
                INSERT INTO offline_hold VALUES(0),(253402300799999);
                CREATE TABLE mirror_queue(state TEXT,generation INTEGER);
                INSERT INTO mirror_queue SELECT '传输中',generation FROM control;
                CREATE TABLE local_inbox(state TEXT,generation INTEGER);
                INSERT INTO local_inbox SELECT '复检',generation FROM control;
                CREATE TABLE local_intake(state TEXT);
                INSERT INTO local_intake VALUES('copying'),('review');
                CREATE TABLE render_jobs(state TEXT);
                INSERT INTO render_jobs VALUES('running'),('completed'),('PRIVATE-a'),('PRIVATE-b');
                CREATE TABLE sample_transfer(state TEXT);
                INSERT INTO sample_transfer VALUES('已中断');
                CREATE TABLE offline_submissions(account TEXT,show_id TEXT,season INTEGER,episode INTEGER,version TEXT,state TEXT);
                INSERT INTO offline_submissions VALUES
                  ('PRIVATE-account','PRIVATE-show',1,1,'x','unknown'),
                  ('PRIVATE-account','PRIVATE-show',1,2,'x','intent'),
                  ('xuji-offline-media','PRIVATE-show',1,3,'a','accepted'),
                  ('xuji-offline-media','PRIVATE-show',1,4,'b','accepted');
                CREATE TABLE sample_delivery(show_id TEXT,season INTEGER,episode INTEGER,digest TEXT,result TEXT);
                INSERT INTO sample_delivery VALUES('PRIVATE-show',1,3,'a',''),('PRIVATE-show',1,4,'b','回读一致');
                CREATE TABLE recovery_schedule(next_check INTEGER);
                INSERT INTO recovery_schedule VALUES(0);
                CREATE TABLE receipt_recheck(due INTEGER);
                INSERT INTO receipt_recheck VALUES(253402300799999);
                CREATE TABLE migration_history(state TEXT);
                INSERT INTO migration_history VALUES('待核实'),('仅留档');
                CREATE TABLE migration_exclusion(cleared INTEGER);
                INSERT INTO migration_exclusion VALUES(0);
                CREATE TABLE migration_ledger(legacy TEXT);
                INSERT INTO migration_ledger VALUES('PRIVATE-legacy');
                """;
            cmd.ExecuteNonQuery();
        }
        var single=OfflineBackup.Create(source,copies);
        check(Has(RestoreInventory.Read(single.Directory),"模拟平台回执","未附平台库",0,true),
            "inventory: missing platform warned for unresolved submissions");
        using(var platform=new Store(source+".simulated-platform.db"))
            platform.CreateFixtureReceipt("PRIVATE-account","PRIVATE-attempt");
        var pair=OfflineBackup.Create(source,copies);
        var baseline=Files(pair.Directory);
        var rows=RestoreInventory.Read(pair.Directory);
        check(Has(rows,"追番计划","等待",1,true)&&Has(rows,"来源暂停","冷却中",1,true)&&
            Has(rows,"来源暂停","原代次已复核",1,true),"inventory: scheduled searches and source cooldown use UTC ticks");
        check(Has(rows,"额度暂缓","未到期",1,true)&&Has(rows,"额度暂缓","到期待核",1,true)&&
            Has(rows,"修订队列","待回查",1,true)&&Has(rows,"修订队列","已撤销",1,false),"inventory: quota and revision holds");
        check(Has(rows,"离线镜像","传输中",1,true)&&Has(rows,"本地收件","复检",1,true)
            &&Has(rows,"在途接收","复制中",1,true)&&Has(rows,"出片","处理中",1,true)
            &&Has(rows,"模拟传输","已中断",1,true),"inventory: durable pipeline checkpoints");
        check(Has(rows,"模拟投稿","结果未知",1,true)&&Has(rows,"模拟投稿","意图未决",1,true)
            &&Has(rows,"模拟投稿","待回读",1,true)&&Has(rows,"模拟投稿","已受理",1,false)
            &&Has(rows,"交付结果","回读一致",1,false)&&Has(rows,"模拟平台回执","已留存",1,false),
            "inventory: accepted with and without open delivery remain distinct");
        check(Has(rows,"回账计划","快照时到期",1,true)&&Has(rows,"回读计划","快照时退避",1,true)
            &&Has(rows,"租约","快照时未到期",1,true),"inventory: schedules evaluated at backup time");
        check(Has(rows,"迁移历史","待核实",1,true)&&Has(rows,"迁移排除","排除中",1,true)
            &&Has(rows,"迁移凭据","结构待核",1,true),"inventory: migration review and unrecognized legacy columns");
        check(Has(rows,"出片","未知状态",2,true)&&rows.All(r=>!r.ToString().Contains("PRIVATE-")),
            "inventory: closed labels collapse arbitrary state and hide sensitive data");
        var isolated=OfflineBackup.Restore(pair.Directory,Path.Combine(root,"isolated"));
        var after=RestoreInventory.Read(isolated.Directory);
        check(Has(after,"运行控制","已停止",1,false)&&Has(after,"租约","旧代次",1,false)
            &&Has(after,"离线镜像","已失效",1,true)&&Has(after,"本地收件","已失效",1,true)
            &&Has(after,"演练任务","已暂停",3,false),"inventory: isolate freezes leases and invalidates pending grants");
        var cancelled=false;
        try{RestoreInventory.Read(pair.Directory,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&rows.SequenceEqual(RestoreInventory.Read(pair.Directory))&&baseline.SequenceEqual(Files(pair.Directory)),
            "inventory: cancelled/repeated reads create no journals or changes");
        File.AppendAllText(Path.Combine(pair.Directory,"offline.db.simulated-platform.db"),"changed");
        check(Refused(pair.Directory),"inventory: damaged partner cannot yield partial report");
        File.WriteAllText(Path.Combine(single.Directory,"offline.db-wal"),"fixture");
        check(Refused(single.Directory),"inventory: active sidecar rejected");
        return Task.CompletedTask;
    }
}
