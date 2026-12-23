using System.Text.Json;
using Xuji.Core;

// Opt-in migration rehearsal. No connection to the desktop profile, Worker or production services.
static class LegacyRehearsal {
    public static void Run(string input,string output){
        input=Path.GetFullPath(input);output=Path.GetFullPath(output);
        if(!Directory.Exists(input)||Directory.Exists(output)||File.Exists(output))throw new IOException("需要只读副本及全新目标目录");
        if(Path.GetDirectoryName(input)!=Path.GetDirectoryName(output)||Path.GetFileName(input)!="input")
            throw new IOException("副本与目标必须是同一演练目录下的独立文件夹");
        for(var dir=new DirectoryInfo(input);dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("不允许链接目录");
        var db=Path.Combine(output,"sandbox.db");
        void Assert(bool ok,string label){
            if(!ok)throw new InvalidDataException(label);
            Console.WriteLine("PASS "+label);
        }
        using(var s=new Store(db)){
            var a=s.PreviewMigration(input);
            var b=s.PreviewMigration(input);
            Assert(a.Files.Length>=5&&a.Files.All(f=>f.Sha256.Length==64)&&a.Fingerprint==b.Fingerprint&&s.Events().Count==0,"source file hashes; two identical read-only previews");
            using(var probe=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=db,Pooling=false}.ToString())){
                probe.Open();
                using var cmd=probe.CreateCommand();
                cmd.CommandText="CREATE TABLE migration_ledger(kind TEXT,key TEXT,source TEXT,digest TEXT,detail TEXT,orphan INTEGER,PRIMARY KEY(kind,key)); CREATE TRIGGER break_commit BEFORE INSERT ON migration_ledger WHEN (SELECT COUNT(*) FROM migration_ledger)=10 BEGIN SELECT RAISE(ABORT,'test_interruption'); END;";
                cmd.ExecuteNonQuery();
                bool interrupted=false;
                try{s.CommitMigration(input,b.Fingerprint);}
                catch(Microsoft.Data.Sqlite.SqliteException ex)when(ex.Message.Contains("test_interruption")){interrupted=true;}
                Assert(interrupted&&s.MigrationLedger().Count==0&&s.Shows().Count==0&&s.MigrationHistory().Count==0&&s.Events().Count==0,"ledger insert interruption rolls back entire batch");
                cmd.CommandText="DROP TRIGGER break_commit; DROP TABLE migration_ledger";cmd.ExecuteNonQuery();
            }
            var m=s.CommitMigration(input,b.Fingerprint);
            File.WriteAllBytes(Path.Combine(output,"diff.private.json"),JsonSerializer.SerializeToUtf8Bytes(m));
            Console.WriteLine($"library {m.SourceShows} -> {m.TargetShows}, history {m.SourceHistory} -> {m.TargetHistory}, conflicts={m.Conflicts}, orphans={m.Orphans}, pending_review={m.Review}");
            var semantic=s.MigrationSemantics();
            foreach(var group in semantic.GroupBy(x=>x.Group))Console.WriteLine($"SEMANTIC {group.Key} rows={group.Count()}");
            Assert(semantic.Count==m.SemanticAdded&&m.SemanticConflicts==0,"separate semantic projection totals match commit");
            foreach(var c in m.Ledgers)Console.WriteLine($"LEDGER {c.Kind} source={c.Source} target={c.Target} conflicts={c.Conflicts} orphans={c.Orphans}");
            Assert(m.Ledgers.All(c=>c.Source==c.Target&&c.New==c.Source)&&s.MigrationLedger().Count==m.Ledgers.Sum(c=>c.Source),"per-kind ledger counts before and after commit");
            var rows=s.Shows();
            Console.WriteLine($"tracking={rows.Count(x=>x.Tracking)}, download={rows.Count(x=>x.Tracking&&x.Download)}, upload={rows.Count(x=>x.Upload)}, full_preferences={rows.Count(x=>s.FullCompletion(x.Id))}");
            Assert(rows.All(x=>!x.Upload||x.Tracking&&x.Download)&&m.SourceHistory==m.TargetHistory&&m.TargetShows+m.Differences.Count(d=>d.Group=="番库"&&d.Result=="冲突")==m.SourceShows,"all rows accounted for; no invalid upload permissions");
            Assert(s.MigrationHistory().All(x=>x.Upload!="submitted"||x.State=="待核实"),"historical submissions isolated for manual review");
            Console.WriteLine($"submitted={s.MigrationHistory().Count(x=>x.Upload=="submitted")}, unmatched={s.MigrationHistory().Count(x=>x.ShowId=="")}");
        }
        using var reopened=new Store(db);
        var next=reopened.PreviewMigration(input);
        Assert(next.SemanticAdded==0&&next.SemanticConflicts==0&&next.Added==0&&reopened.CommitMigration(input,next.Fingerprint).Added==0&&reopened.Events().Count(x=>x.Kind=="MIGRATION")==1,"second import after reopen creates no rows or duplicate events");
        Assert(reopened.Control().Intent=="stopped"&&reopened.Jobs().Count+reopened.Intakes().Count+reopened.RenderJobs().Count+reopened.Submissions().Count==0,"isolated database stopped, no runnable tasks, no live submissions");
        var data=ArchiveReconcile.ReadLegacy(Path.Combine(input,"01-B站投稿流水线","pipeline_state.json"));
        var originals=reopened.MigrationHistory().Where(x=>x.Upload=="submitted").ToDictionary(x=>x.Index);
        var shows=reopened.Shows().ToDictionary(x=>x.Id);
        var summary=ReceiptSummary.FromHistory(data);
        Assert(data.Rows.Length==originals.Count&&data.Rows.All(row=>originals.TryGetValue(row.Index,out var entry)&&
            entry.State=="待核实"&&entry.Episode==row.Episode.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
            (row.SiteId==""||row.SiteId==entry.ShowId)),"each submitted receipt matches historical index, explicit site and episode");
        var unmatched=data.Rows.Where(r=>!shows.TryGetValue(originals[r.Index].ShowId,out var show)||show.Season!=r.Collection).ToList();
        Console.WriteLine($"receipt_days={summary.Days.Length}, submitted={data.Rows.Length}, explicit_site={data.Rows.Count(x=>x.SiteId!="")}, collection_mismatches={unmatched.Count}, no_independent_season={data.Rows.Count(x=>x.Season==null)}");
        Assert(summary.Total.Published==0&&summary.Total.Joined==0&&summary.Total.Sorted==0&&summary.Total.Issues==summary.Rows.Length,
            "historical receipts cannot establish publication, membership or order without platform data");
        Assert(reopened.Inbox().Count==0&&reopened.DownloadWaitStatus(DateTimeOffset.UtcNow).Rows.Length==0&&
            reopened.SummarizeReceipts(DateTimeOffset.UtcNow).Rows.Length==0,"migration never arms watchers or seeds active receipts");
        var snapshot=OfflineBackup.Create(db,Path.Combine(output,"snapshot"));
        var restored=OfflineBackup.Restore(snapshot.Directory,Path.Combine(output,"restore"));
        var verified=OfflineBackup.Verify(restored.Directory).Files.Single();
        using(var copy=new Store(Path.Combine(restored.Directory,verified.Name))){
            string Digest(Store data)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{history=data.MigrationHistory(),facts=data.MigrationLedger(),semantics=data.MigrationSemantics(),shows=data.Shows().OrderBy(x=>x.Id)})));
            Console.WriteLine($"Snapshot {snapshot.Files.Single().Sha256} restored {verified.Sha256} (generation fence); business {Digest(copy)}");
            Assert(Digest(reopened)==Digest(copy)&&copy.MigrationLedger().All(x=>x.Detail.Contains("待核实"))&&copy.Control().Intent=="stopped","restored business digest and review holds match original");
            Assert(copy.PreviewMigration(input).Added==0&&verified.Tables["migration_ledger"]==copy.MigrationLedger().Count,"restored ledger replay is idempotent");
        }
        Assert(verified.Tables["local_inbox"]==0&&verified.Tables["offline_submissions"]==0,"empty inbox and active submissions survive restore");
        Assert(verified.Intent=="stopped"&&verified.Tables["shows"]==reopened.Shows().Count&&verified.Tables["migration_history"]==reopened.MigrationHistory().Count,"snapshot and isolated restore agree on show/history counts");
    }
}
