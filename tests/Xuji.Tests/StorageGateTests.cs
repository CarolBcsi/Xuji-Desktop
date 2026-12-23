using System.Reflection;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class StorageGateTests {
    // The fixtures are generated here; never change disk capacity, ACLs or any
    // user's database. max_page_count returns SQLite's own SQLITE_FULL.
    public static void Run(string temp,Action<bool,string> check){
        void Assert(bool ok,string label)=>check(ok,"01-07 写保护 "+label);
        var root=Directory.CreateDirectory(Path.Combine(temp,"fault-"+Guid.NewGuid().ToString("N"))).FullName;
        string Db(string name)=>Path.Combine(root,name+".db");
        static bool Denied(Action work){
            try{work();return false;}
            catch(Exception ex)when(ex is IOException or InvalidDataException or InvalidOperationException or SqliteException){return true;}
        }
        static object? Sql(SqliteConnection conn,string sql){
            using var c=conn.CreateCommand();c.CommandText=sql;return c.ExecuteScalar();
        }
        static object? Direct(string path,string sql){
            using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            conn.Open();return Sql(conn,sql);
        }
        static SqliteConnection Fixture(Store s)=>(SqliteConnection)typeof(Store).GetField("db",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(s)!;
        static bool NoOpen(string path)=>Denied(()=>{using var db=new Store(path);});
        var first=Db("first");
        var states=Enumerable.Range(0,5).AsParallel().Select(_=>{using var db=new Store(first);return db.Control();}).ToArray();
        Assert(states.All(x=>x==("stopped",0))&&OfflineBackup.Inspect(first).Tables["control"]==1,"并发首次启动仅一套初始库");
        var cacheBefore=Direct(first,"PRAGMA main.cache_size");
        using(var a=new Store(first))
        using(var b=new Store(first)){
            Assert(Sql(Fixture(a),"PRAGMA main.cache_size") is -512L&&Sql(Fixture(b),"PRAGMA main.cache_size") is -512L,
                "并发池连接分别使用 512 KiB 页缓存目标");
        }
        Assert(Equals(cacheBefore,Direct(first,"PRAGMA main.cache_size")),"连接页缓存目标不写入数据库");
        foreach(var size in new[]{0,12,8192}){
            var path=Db("bad"+size);
            File.WriteAllBytes(path,Enumerable.Repeat((byte)21,size).ToArray());
            var hash=MediaEngine.Hash(path);
            Assert(NoOpen(path)&&MediaEngine.Hash(path)==hash,"空库或坏页不初始化 "+size);
        }
        var orphan=Db("orphan");File.WriteAllText(orphan+"-wal","fixture");
        Assert(NoOpen(orphan)&&!File.Exists(orphan)&&File.ReadAllText(orphan+"-wal")=="fixture","孤立 WAL 阻止创建空主库");
        var other=Db("other");
        Direct(other,"CREATE TABLE unrelated(x TEXT); INSERT INTO unrelated VALUES('原件')");
        var before=MediaEngine.Hash(other);
        Assert(NoOpen(other)&&MediaEngine.Hash(other)==before&&Direct(other,"SELECT x FROM unrelated") as string=="原件","未知 SQLite 不加表不改原件");
        int index=0;
        foreach(var sql in new[]{"DELETE FROM control","UPDATE control SET generation=-1","UPDATE control SET generation='损坏'","UPDATE control SET intent='???'","DROP TABLE imports"}){
            var path=Db("core"+ ++index);
            using(var db=new Store(path))db.SeedDrill();
            Direct(path,sql);
            Assert(NoOpen(path)&&Direct(path,"SELECT count(*) FROM jobs") is 3L,"基础状态损坏不补写 "+index);
        }
        var damaged=Db("drift");
        using(var live=new Store(damaged)){
            live.StartDrill();
            Direct(damaged,"UPDATE control SET generation=-1");
            Assert(Denied(live.SeedDrill)&&Denied(live.RecoverInterruptedTransfers)&&live.Jobs().Count==0,
                "已打开连接发现代次变坏，事务与直接恢复均阻断");
        }
        var leases=Db("locks");
        using(var s=new Store(leases)){
            s.StartDrill();
            var now=DateTimeOffset.UtcNow;
            var ttl=TimeSpan.FromSeconds(30);
            var a=s.TryAcquireLease("bad","first",now,ttl)!;
            var b=s.TryAcquireLease("other","first",now,ttl)!;
            Direct(leases,"UPDATE leases SET expires=-1 WHERE resource='bad'");
            Assert(Denied(()=>s.TryAcquireLease("bad","new",now,ttl))&&!s.ReleaseLease(a),"负到期值不能抢占或错误释放");
            Direct(leases,"UPDATE leases SET expires=0,owner=' ' WHERE resource='bad'");
            Assert(Denied(()=>s.TryAcquireLease("bad","new",now,ttl))&&Store.StorageReport(leases).Contains("异常租约：1"),"空所有者保留待核实并可诊断");
            Direct(leases,"UPDATE leases SET owner='first', generation=999 WHERE resource='bad'");
            Assert(Denied(()=>s.TryAcquireLease("bad","new",now,ttl)),"未来代次不被重置");
            Direct(leases,"UPDATE leases SET generation=1,fence='?' WHERE resource='bad'");
            Assert(Denied(()=>s.TryAcquireLease("bad","new",now,ttl))&&Direct(leases,"SELECT fence FROM leases WHERE resource='bad'") as string=="?","异常围栏令牌保持不变");
            Assert(!s.ReleaseLease(b with{Owner="other"})&&s.RenewLease(b,now.AddSeconds(1),ttl)&&s.ReleaseLease(b),"局部故障不清其他合法锁");
        }
        var held=Db("held");
        using(var live=new Store(held)){
            live.StartDrill();
            var events=live.Events().Count;var gen=live.Control().Generation;
            File.WriteAllText(held+".write-hold","another owner");
            Assert(Denied(live.SeedDrill)&&live.Jobs().Count==0,"运行中外部保护阻止队列入库");
            Assert(Denied(()=>live.UpsertLibraryShow("id","名字","",[],""))&&live.Shows().Count==0,"阻止追番库写入");
            Assert(Denied(()=>live.BeginOfflineSubmission("test","id",1,1,"v",gen)),"阻止受理意图写入");
            Assert(Denied(()=>live.TryAcquireLease("a","b",DateTimeOffset.UtcNow,TimeSpan.FromSeconds(1))),"阻止领取新租约");
            Assert(Denied(live.RecoverIntakes)&&Denied(live.RecoverInterruptedRenders)&&Denied(live.RecoverInterruptedTransfers),"中断恢复入口统一阻断");
            Assert(NoOpen(held)&&File.ReadAllText(held+".write-hold")=="another owner"&&live.Events().Count==events,"重开仍保留未知保护标记和事件");
            Assert(Store.StorageReport(held).Contains("保护标记"),"写保护期间仍能只读核实");
        }
        var full=Db("page-limit");
        using(var live=new Store(full))
        using(var peer=new Store(full)){
            live.UpsertLibraryShow("saved","原有条目","",[],"");
            var initial=live.Events().Count;
            var connection=Fixture(live);
            var pages=(long)Sql(connection,"PRAGMA page_count")!;
            Sql(connection,"PRAGMA max_page_count="+pages);
            var code=0;
            try{live.UpsertLibraryShow("extra","新条目","",Enumerable.Range(1,20).Select(x=>new string('云',170)+x).ToArray(),"");}
            catch(SqliteException ex){code=ex.SqliteErrorCode;}
            Assert(code==13&&live.Shows().Single().Id=="saved"&&live.Events().Count==initial,"页数限额触发 SQLITE_FULL，事务回滚、不误报回滚错误");
            Assert(File.Exists(full+".write-hold")&&Denied(peer.StartDrill)&&Denied(live.SeedDrill),"故障锁存，当前及其他连接均阻止后续写入");
            var snapshot=OfflineBackup.Create(full,Path.Combine(root,"backups"));
            Assert(OfflineBackup.Verify(snapshot.Directory).Files.Single().Tables["shows"]==1,"写入受阻后仍允许核验快照");
        }
        var ro=Db("readonly");
        using(var s=new Store(ro)){
            Sql(Fixture(s),"PRAGMA query_only=ON");
            Assert(Denied(s.SeedDrill)&&File.Exists(ro+".write-hold")&&s.Jobs().Count==0,"SQLite 只读错误触发保护");
        }
        using(var s=new Store(first)){
            s.SeedDrill();
            Assert(s.Jobs().Count==3,"其他数据库不受本库故障影响");
        }
    }
}

