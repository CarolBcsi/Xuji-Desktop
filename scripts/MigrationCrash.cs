using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO;

var input=Path.GetFullPath(args[0]);
var work=Path.GetFullPath(args[1]);
if(Path.GetFileName(input)!="input"||Path.GetDirectoryName(input)!=Path.GetDirectoryName(work)
    ||!Path.GetFileName(work).StartsWith("interrupt-")||!Directory.Exists(work))
    throw new IOException("Requires private rehearsal paths");
var db=Path.Combine(work,"target.db");
var mark=Path.Combine(work,"checkpoint");
void Test(bool ok,string what){
    if(!ok)throw new Exception(what);
    Console.WriteLine("PASS "+what);
}
static string Digest(Store s)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
    new{shows=s.Shows().OrderBy(x=>x.Id),history=s.MigrationHistory(),ledger=s.MigrationLedger(),semantics=s.MigrationSemantics()})));
if(args.Length==3&&args[2]=="--interrupt"){
    using var child=new Store(db);
    var sqlite=(SqliteConnection)typeof(Store).GetField("db",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(child)!;
    sqlite.CreateFunction<int>("checkpoint",()=>{
        using(var stream=new FileStream(mark,FileMode.CreateNew,FileAccess.Write)){
            stream.WriteByte(1);stream.Flush(true);
        }
        Thread.Sleep(40000);
        throw new TimeoutException();
    });
    using var statement=sqlite.CreateCommand();
    statement.CommandText="""
        PRAGMA cache_size=6;
        CREATE TEMP TRIGGER mid_import AFTER INSERT ON main.migration_ledger
        WHEN NEW.rowid=1500 BEGIN SELECT checkpoint(); END;
        """;
    statement.ExecuteNonQuery();
    var preview=child.PreviewMigration(input);
    child.CommitMigration(input,preview.Fingerprint);
    throw new Exception("No checkpoint");
}
if(File.Exists(db)||File.Exists(mark))throw new IOException("New test sandbox required");
Test(Store.InstalledVersion==args[2],"migration crash harness uses verified packaged library");
BackupResult before;
string empty;
using(var original=new Store(db)){
    original.ActivateRelease(args[2]);
    using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db,Pooling=false}.ToString());c.Open();
    using var command=c.CreateCommand();
    command.CommandText="CREATE TABLE migration_ledger(kind TEXT NOT NULL,key TEXT NOT NULL,source TEXT NOT NULL,digest TEXT NOT NULL,detail TEXT NOT NULL,orphan INTEGER NOT NULL,PRIMARY KEY(kind,key))";
    command.ExecuteNonQuery();
    empty=Digest(original);
    before=OfflineBackup.Create(db,Path.Combine(work,"backup-before"));
}
SqliteConnection.ClearAllPools();
var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
start.ArgumentList.Add(input);start.ArgumentList.Add(work);start.ArgumentList.Add("--interrupt");
using(var proc=Process.Start(start)!){
    try{
        var until=DateTime.UtcNow.AddSeconds(25);
        while(!proc.HasExited&&!File.Exists(mark)&&DateTime.UtcNow<until)Thread.Sleep(20);
        Test(!proc.HasExited&&File.Exists(mark)&&new FileInfo(db+"-wal").Length>32,"checkpoint after ledger row 1500, SQLite WAL contains uncommitted pages");
    }finally{
        if(!proc.HasExited)proc.Kill();
        if(!proc.WaitForExit(8000))throw new TimeoutException();
    }
}
using var reopened=new Store(db);
Test(Digest(reopened)==empty&&reopened.Control().Intent=="stopped"&&!reopened.Events().Any(x=>x.Kind=="MIGRATION"),"hard process interruption loses no previous state and exposes zero partial records");
var preview2=reopened.PreviewMigration(input);
var merged=reopened.CommitMigration(input,preview2.Fingerprint);
Test(merged.SourceShows==merged.TargetShows&&merged.SourceHistory==merged.TargetHistory&&merged.Ledgers.All(x=>x.Source==x.Target)&&merged.Conflicts==0,"full copy rerun reconciles shows, history and all ledger categories");
Test(merged.SemanticConflicts==0&&merged.SemanticAdded==reopened.MigrationSemantics().Count&&merged.SemanticAdded==preview2.SemanticAdded,"separate historical semantics survive full rerun");
Test(reopened.PreviewMigration(input) is {Added:0,SemanticAdded:0,SemanticConflicts:0}&&reopened.Events().Count(x=>x.Kind=="MIGRATION")==1,"subsequent import has zero new work and one event");
var review=reopened.MigrationReviews(input);
Test(review.Block==""&&review.Invalid==0&&review.Pending==merged.Orphans&&review.Confirmed==0,"all isolated orphans remain pending manual review");
Test(review.Items.Select(x=>x.Key).Distinct().Count()==merged.Orphans&&review.Items.All(x=>x.Events.Length==0&&x.Evidence.Length==64&&x.Fingerprint.Length==64),"unique evidence hashes and no synthetic signoff in migration");
var audit=reopened.AuditMigration(input);
var sum=audit.Summary;
Console.WriteLine($"AUDIT files {sum.Files}, shows {sum.TargetShows}, history {sum.TargetHistory}, pending {sum.PendingHistory}, orphans {sum.Orphans}, ledgers {sum.Ledgers.Sum(x=>x.Matched)}, links {sum.Links.Sum(x=>x.Matched)}, conflicts {sum.Conflicts}");
Test(sum.Files==282&&sum.TargetShows==87&&sum.TargetHistory==332&&sum.Orphans==179&&sum.ReviewConfirmed==0&&sum.ReviewPending==179,"40 full audit covers isolated inputs, shows, history and pending orphans");
Test(sum.Ledgers.Length==31&&sum.Ledgers.All(x=>x.Source==x.Matched&&x.Target==x.Matched)&&sum.Links.Length==10&&sum.Links.All(x=>x.Expected==x.Matched&&x.Stored==x.Matched),"40 full audit reconciles all business ledgers and side tables");
var exported=reopened.ExportMigrationAudit(input,Path.Combine(work,"redacted"),audit.Fingerprint);
Test(File.Exists(exported)&&!File.ReadAllText(exported).Contains("Findings")&&sum.Local.Jobs==0,"40 redacted export leaves migrated history inert");
var after=OfflineBackup.Create(db,Path.Combine(work,"backup-after"));
void Revert(BackupResult backup,string digest,string phase){
    var restored=OfflineBackup.Restore(backup.Directory,Path.Combine(work,phase));
    var diff=BackupCompare.Compare(backup.Directory,restored.Directory,true).GetAwaiter().GetResult();
    Test(diff.Matched,"40 "+phase+" isolated restore passes per-row content comparison");
    var verified=OfflineBackup.Verify(restored.Directory).Files.Single();
    Console.WriteLine($"{phase} backup {backup.Files.Single().Sha256} restored {verified.Sha256} business {digest}");
    using var r=new Store(Path.Combine(restored.Directory,verified.Name));
    Test(Digest(r)==digest&&r.Control().Intent=="stopped"&&verified.Generation==backup.Files.Single().Generation+1&&
        backup.Files.Single().Tables.All(x=>verified.Tables[x.Key]==x.Value),phase+" isolated restore: business hash and table counts match, generation advanced");
    Test(r.MigrationHistory().Where(x=>x.Upload=="submitted").All(x=>x.State=="待核实")&&
        r.MigrationLedger().All(x=>x.Detail.Contains("待核实"))&&r.Jobs().Count==0,phase+" held records stay isolated, no runnable work");
}
Revert(before,empty,"pre-import");
Revert(after,Digest(reopened),"post-import");

// Optional previous rehearsal is a verified backup, never the original database.
// Exercise the real upgrade path: existing 31-category ledger -> semantic side table.
var previous=Path.Combine(Path.GetDirectoryName(input)!,"output","snapshot");
if(Directory.Exists(previous)){
    var snapshot=Directory.GetDirectories(previous,"snapshot-*").Single();
    foreach(var directory in new[]{Path.GetDirectoryName(previous)!,previous,snapshot})
        if(File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked backup directory");
    var old=OfflineBackup.Verify(snapshot).Files.Single();
    var restored=OfflineBackup.Restore(snapshot,Path.Combine(work,"legacy-copy"));
    var file=Path.Combine(restored.Directory,old.Name);
    using(var upgraded=new Store(file)){
        Test(upgraded.Control().Intent=="stopped"&&upgraded.MigrationSemantics().Count==0,"prior ledger snapshot starts stopped without semantic projection");
        var baseline=Digest(upgraded);
        var pending=upgraded.PreviewMigration(input);
        Test(pending.Added==0&&pending.Conflicts==0&&pending.SemanticAdded==merged.SemanticAdded&&pending.SemanticConflicts==0,"existing ledger backfill is side-table only");
        using var gate=new CancellationTokenSource();gate.Cancel();
        bool cancelled=false;
        try{upgraded.CommitMigration(input,pending.Fingerprint,gate.Token);}catch(OperationCanceledException){cancelled=true;}
        Test(cancelled&&Digest(upgraded)==baseline,"cancelled backfill preserves old business digest");
        upgraded.CommitMigration(input,pending.Fingerprint);
        Test(Digest(upgraded)==Digest(reopened),"incremental and fresh migrations converge to identical business digest");
        var rows=upgraded.MigrationSemantics();
        var orphans=rows.Where(x=>x.Group=="孤儿依据").ToArray();
        Test(orphans.Length==merged.Orphans&&orphans.All(x=>x.Detail.Contains("不自动归并")),"all orphan evidence is classified, not activated");
        foreach(var marker in new[]{"处置账本身","处置账同索引","处置账未见","有解绑记录","未见解绑记录"})
            Console.WriteLine($"CLASS {marker} {orphans.Count(x=>x.Detail.Contains(marker))}");
        Test(rows.Count(x=>x.Group=="权限依据")==merged.SourceShows&&rows.Count(x=>x.Group=="旧审核")==merged.SourceHistory,"side table covers every permission origin and historical review");
    }
    using var clean=new Store(file);
    Test(clean.PreviewMigration(input) is {Added:0,Conflicts:0,SemanticAdded:0,SemanticConflicts:0}&&
        clean.Control().Intent=="stopped"&&clean.Jobs().Count==0&&clean.Submissions().Count==0,"incremental projection stays idempotent and inert after reopen");
    var oldReview=clean.MigrationReviews(input);
    Test(oldReview.Items.Select(x=>(x.Key,x.Evidence,x.State)).SequenceEqual(review.Items.Select(x=>(x.Key,x.Evidence,x.State))),"backfill and clean import have identical per-item review evidence");
    Test(OfflineBackup.Verify(snapshot).Files.Single().Sha256==old.Sha256,"prior rehearsal backup remains unchanged");
}

