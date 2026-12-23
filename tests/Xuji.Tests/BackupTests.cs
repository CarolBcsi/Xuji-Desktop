using Xuji.Core;
using Microsoft.Data.Sqlite;

public static class BackupTests {
    public static void Run(string folder, Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(folder,"backup-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Path.Combine(home,"test.db");
        var root=Path.Combine(home,"backups");
        bool Rejected(Action action){
            try{action();return false;}
            catch(Exception ex) when(ex is IOException or InvalidDataException or SqliteException or InvalidOperationException){return true;}
        }
        check(Rejected(()=>OfflineBackup.Inspect(source))&&!File.Exists(source),"01-07 health never initializes a missing database");
        var corrupt=Path.Combine(home,"damaged.db");
        File.WriteAllText(corrupt,"corrupt fixture");
        var prior=MediaEngine.Hash(corrupt);
        check(Rejected(()=>OfflineBackup.Create(corrupt,root))&&MediaEngine.Hash(corrupt)==prior,"01-07 corruption fails closed and preserves original");
        using var live=new Store(source);
        live.EnsureMediaFixture();live.StartDrill();live.SeedDrill();

        check(live.SampleContinuity(DateTimeOffset.UtcNow,live.Control().Generation),"01-07 continuity schema enabled before snapshot");
        var foreign=Path.Combine(home,"custom.db");
        using(var fixture=new Store(foreign)){
            fixture.Continuity(DateTimeOffset.UtcNow);
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=foreign,Pooling=false}.ToString());
            db.Open();using var ddl=db.CreateCommand();
            ddl.CommandText="DROP TRIGGER continuity_event_deleted; CREATE TRIGGER continuity_event_deleted AFTER DELETE ON events BEGIN SELECT 1; END";
            ddl.ExecuteNonQuery();
            check(Rejected(()=>OfflineBackup.Inspect(foreign)),"01-07 reject nonstandard trigger with same name");
        }
        var single=OfflineBackup.Create(source,Path.Combine(home,"standalone"));
        check(OfflineBackup.Verify(single.Directory).Files.Length==1,"01-07 single database without platform supported");
        var broken=Path.Combine(home,"broken-pair.db");
        using var healthy=new Store(broken);
        var invalid=broken+".simulated-platform.db";

        using(var bad=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=invalid,Pooling=false}.ToString())){
            bad.Open();
            using var sql=bad.CreateCommand();
            sql.CommandText="CREATE TABLE unrelated(id INTEGER PRIMARY KEY)";
            sql.ExecuteNonQuery();
        }
        var unchanged=MediaEngine.Hash(invalid);
        var interrupted=Path.Combine(home,"interrupted");
        check(Rejected(()=>OfflineBackup.Create(broken,interrupted))&&MediaEngine.Hash(invalid)==unchanged,
            "01-07 invalid partner rejects whole snapshot");
        check(Directory.EnumerateDirectories(interrupted,"*.partial").Count()==1&&OfflineBackup.ListSnapshots(interrupted).Length==0
            &&!File.Exists(Path.Combine(interrupted,".snapshot.lock")),"01-07 failed copy retains partial, releases token and hides incomplete set");
        var version=live.Control();
        var lease=live.TryAcquireLease("backup-fixture","test-owner",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(4))!;
        using var backend=new Store(source+".simulated-platform.db");
        backend.CreateFixtureReceipt("sample","receipt");
        check(OfflineBackup.Inspect(source).Tables["shows"]==1,"01-07 read-only health includes uncheckpointed WAL rows");
        check(Rejected(()=>OfflineBackup.Create(source,root,long.MaxValue))&&live.Control()==version,"01-07 reserve-space gate fails before copying");
        Directory.CreateDirectory(root);
        var marker=Path.Combine(root,".snapshot.lock");
        File.WriteAllText(marker,"existing-owner");
        check(Rejected(()=>OfflineBackup.Create(source,root))&&File.ReadAllText(marker)=="existing-owner","01-07 unknown owner lock preserved");
        var safe=Path.Combine(home,"safe");
        var copy=OfflineBackup.Create(source,safe);
        check(copy.Files.Length==2&&copy.Files[1].Tables["fixture_receipts"]==1&&copy.Files[0].Intent=="simulation","01-07 online pair snapshot covers fixture platform");
        check(!File.Exists(Path.Combine(safe,".snapshot.lock"))&&live.Control()==version&&live.ReleaseLease(lease),"01-07 backup releases its own lock only");
        live.UpsertLibraryShow("extra","新番","新番",[],"");
        check(OfflineBackup.Verify(copy.Directory).Files[0].Tables["shows"]==1&&live.Shows().Count==2,"01-07 snapshot independent of subsequent writes");
        var isolated=OfflineBackup.Restore(copy.Directory,Path.Combine(home,"isolated"));

        var restored=isolated.Files[0];
        using(var ro=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(isolated.Directory,restored.Name),Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString())){
            ro.Open();
            using var count=ro.CreateCommand();
            count.CommandText="SELECT COUNT(*) FROM jobs WHERE state='paused'";
            check(Convert.ToInt64(count.ExecuteScalar())==3&&live.Jobs().Count(x=>x.State=="ready")==3,"01-07 restored jobs paused without changing live jobs");
        }
        check(restored.Intent=="stopped"&&restored.Generation==version.Generation+1&&restored.Tables["shows"]==1,"01-07 isolated restore stopped and generation fenced");
        check(OfflineBackup.Verify(isolated.Directory).Files[1].Sha256==copy.Files[1].Sha256&&live.Control()==version,"01-07 restored fixture hash matches and live state unchanged");
        var second=OfflineBackup.Restore(copy.Directory,Path.Combine(home,"isolated"));
        check(second.Directory!=isolated.Directory&&OfflineBackup.Verify(isolated.Directory).Files[0].Sha256==restored.Sha256,"01-07 repeat restore uses another directory");

        var manifest=Path.Combine(copy.Directory,"snapshot.json");
        var clean=File.ReadAllText(manifest);
        File.WriteAllText(manifest,clean.Replace(copy.Files[0].Sha256,new string('0',64)));
        check(Rejected(()=>OfflineBackup.Verify(copy.Directory)),"01-07 manifest hash mismatch rejected");
        File.WriteAllText(manifest,clean);
        File.AppendAllText(Path.Combine(copy.Directory,copy.Files[1].Name),"tamper");
        check(Rejected(()=>OfflineBackup.Restore(copy.Directory,Path.Combine(home,"rejected")))&&!Directory.Exists(Path.Combine(home,"rejected")),"01-07 tampered backup rejected before restore");
    }
}
