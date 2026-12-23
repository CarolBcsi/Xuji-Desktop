using System.Text.Json;
using Xuji.Core;

public static class MigrationTests {
    public static void Run(string folder,Action<bool,string> check){
        var root=Path.Combine(folder,"migration-"+Guid.NewGuid().ToString("N"));
        var source=Path.Combine(root,"source");
        var monitor=Directory.CreateDirectory(Path.Combine(source,"02-追番监控")).FullName;
        var pipeline=Directory.CreateDirectory(Path.Combine(source,"01-B站投稿流水线")).FullName;
        var map=Path.Combine(monitor,"monitor_map.json");
        var state=Path.Combine(pipeline,"pipeline_state.json");
        var dbFile=Path.Combine(root,"new.db");
        const string raw="""
            {"items":[
            {"id":"a","site":"甲","local":"甲本地","enabled":true,"downloadEnabled":true,"uploadEnabled":true,"seasonId":123},
            {"id":"b","site":"乙","localAliases":["旧 名"],"enabled":true,"downloadEnabled":true,"uploadEnabled":true},
            {"id":"c","site":"丙","enabled":true,"uploadEnabled":true},
            {"id":"d","site":"丁","seasonId":321}]}
            """;
        File.WriteAllText(map,raw);
        File.WriteAllText(Path.Combine(monitor,"下载名单.json"),"""{"items":[{"id":"a","enabled":true},{"id":"b","enabled":true},{"id":"x","enabled":false}]}""");
        File.WriteAllText(Path.Combine(monitor,"下载名单_整部补全.json"),"""{"items":[{"id":"b"}]}""");
        File.WriteAllText(Path.Combine(monitor,"upload_rules.json"),"""{"skip":["旧名"]}""");
        File.WriteAllText(state,"""{"items":[{"idx":10,"anime":"旧名","ep":1,"render":"done","upload":"running","src":"ignore-me"},{"idx":11,"anime":"孤儿","ep":2,"render":"pending","upload":"pending"}]}""");
        File.WriteAllText(Path.Combine(monitor,"runtime_settings.json"),"not-parsed");
        static bool Rejected<T>(Action act) where T:Exception{
            try{act();return false;}catch(T){return true;}
        }
        using(var db=new Store(dbFile)){
            db.UpsertLibraryShow("d","丁新名","",[],"321");
            db.UpsertLibraryShow("e","目标独有","",[],"");
            var a=db.PreviewMigration(source);
            var b=db.PreviewMigration(source);
            check(a.Fingerprint==b.Fingerprint&&a.Files.Length==5&&a.Files.All(x=>x.Sha256.Length==64)&&db.Shows().Count==2,"迁移两次预检一致且不写番库");
            check(a.Added==5&&a.Orphans==2&&a.Conflicts==1&&a.Review==1&&a.Differences.Any(x=>x.Result=="目标独有"),"迁移逐项统计、冲突、孤儿和目标独有");
            File.AppendAllText(map," ");
            check(Rejected<InvalidOperationException>(()=>db.CommitMigration(source,a.Fingerprint))&&db.MigrationHistory().Count==0,"源变更使迁移预检失效");
            File.WriteAllText(map,raw);
            db.SetFullCompletion("d",true);
            check(Rejected<InvalidOperationException>(()=>db.CommitMigration(source,a.Fingerprint))&&db.Shows().Count==2,"目标变更使迁移预检失效");
            using var cts=new CancellationTokenSource();
            cts.Cancel();
            check(Rejected<OperationCanceledException>(()=>db.PreviewMigration(source,cts.Token)),"迁移支持取消");
            db.StartDrill();
            check(Rejected<InvalidOperationException>(()=>db.PreviewMigration(source)),"运行时阻止迁移");
            db.Stop();
            var preview=db.PreviewMigration(source);
            using(var probe=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=dbFile,Pooling=false}.ToString())){
                probe.Open();
                using var cmd=probe.CreateCommand();
                cmd.CommandText="CREATE TRIGGER stop_halfway BEFORE INSERT ON shows WHEN NEW.id='b' BEGIN SELECT RAISE(ABORT,'synthetic interruption'); END;";
                cmd.ExecuteNonQuery();
                check(Rejected<Microsoft.Data.Sqlite.SqliteException>(()=>db.CommitMigration(source,preview.Fingerprint))
                    &&db.Shows().Count==2&&db.MigrationHistory().Count==0&&!db.Events().Any(x=>x.Kind=="MIGRATION"),"第二条写入异常整批回滚，不留半条账");
                cmd.CommandText="DROP TRIGGER stop_halfway";
                cmd.ExecuteNonQuery();
            }
            var merged=db.CommitMigration(source,preview.Fingerprint);
            var shows=db.Shows().ToDictionary(x=>x.Id);
            check(merged.Committed&&merged.TargetShows==5&&merged.TargetHistory==2&&shows["d"].Site=="丁新名"&&db.FullCompletion("d"),"迁移不覆盖目标和冲突");
            check(shows["a"].Upload&&shows["b"].Download&&!shows["b"].Upload&&!shows["c"].Download&&!shows["c"].Upload&&db.FullCompletion("b"),"映射下载许可、别名排除、缺省关闭和整部补全");
            var ledger=db.MigrationHistory();
            check(ledger[0].ShowId=="b"&&ledger[0].State=="待核实"&&ledger[1].ShowId==""&&db.Jobs().Count==0&&db.Control().Intent=="stopped","在途转待核实，孤儿隔离，不创建任务");
            check(File.ReadAllText(map)==raw&&!JsonSerializer.Serialize(new{ledger,merged}).Contains("ignore-me"),"不回写源，不导出旧素材路径");
        }
        using var reopened=new Store(dbFile);
        var next=reopened.PreviewMigration(source);
        check(next.Added==0&&reopened.CommitMigration(source,next.Fingerprint).Added==0&&reopened.Events().Count(x=>x.Kind=="MIGRATION")==1,"迁移重开幂等，无重复审计写入");
        check(reopened.MigrationExcluded("b")&&Rejected<InvalidOperationException>(()=>reopened.SetPermission("b","upload",true))
            &&!reopened.BatchPermission(["b"],"upload",true).Single().Success,"02-09.01 migration skip persists after reopen and blocks single and bulk");
        var excluded=reopened.Shows().Single(x=>x.Id=="b");
        reopened.StartDrill();
        check(Rejected<InvalidOperationException>(()=>reopened.ReviewMigrationExclusion(excluded)),"02-09.01 running queue blocks migration release");
        reopened.Stop();reopened.ReviewMigrationExclusion(excluded);
        check(!reopened.MigrationExcluded("b")&&!reopened.Shows().Single(x=>x.Id=="b").Upload,"02-09.01 explicit migration release keeps upload off");
        File.WriteAllText(map,"""{"items":[{"id":"a","site":"甲"},{"id":"a","site":"乙"}]}""");
        check(Rejected<InvalidDataException>(()=>reopened.PreviewMigration(source))&&reopened.Shows().Count==5,"重复源 ID 整批拒绝");
        File.WriteAllText(map,raw);
        File.WriteAllText(state,"""{"items":[{"idx":12,"anime":"甲","siteId":"b","upload":"submitted"},{"idx":13,"anime":"新名","siteId":"a","upload":"submitted"}]}""");
        var change=reopened.PreviewMigration(source);
        check(change.Orphans==2&&change.Review==2,"conflicting site ID and alias isolated; renamed show resolved by ID");
        File.WriteAllText(state,"{");
        check(Rejected<InvalidDataException>(()=>reopened.PreviewMigration(source))&&reopened.MigrationHistory().Count==2,"损坏源阻断迁移，保留旧记录");
    }
}

