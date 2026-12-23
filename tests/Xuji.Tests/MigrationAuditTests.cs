using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;
static class MigrationAuditTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"migration-audit-"+Guid.NewGuid().ToString("N"))).FullName;
        var input=Path.Combine(root,"source");
        var p=Directory.CreateDirectory(Path.Combine(input,"01-B站投稿流水线")).FullName;
        var m=Directory.CreateDirectory(Path.Combine(input,"02-追番监控")).FullName;
        var output=Path.Combine(root,"redacted");
        var dbFile=Path.Combine(root,"sandbox.db");
        File.WriteAllText(Path.Combine(m,"monitor_map.json"),"""{"items":[{"id":"PRIVATE123","site":"HiddenTitle","seasonId":323456789}]}""");
        File.WriteAllText(Path.Combine(m,"publication_verification.json"),"""{"rows":[{"idx":1,"reason":"PRIVATE-REASON","aid":987654321}]}""");
        var state=Path.Combine(p,"pipeline_state.json");
        const string data="""
        {"autostart":"PRIVATE-START","items":[{"profile":"PRIVATE-PROFILE","idx":1,"anime":"HiddenTitle","ep":1,"render":"done","upload":"submitted","replacement":{"attempt":1,"tail":"PRIVATE/审核.mp4"}},
                   {"idx":2,"anime":"HiddenTitle","ep":2,"render":"done","upload":"pending"},
                   {"idx":3,"anime":"HiddenTitle","ep":3,"render":"running","upload":"unknown"}]}
        """;
        File.WriteAllText(state,data);
        File.WriteAllText(Path.Combine(p,"plan.json"),"""{"plan":[]}""");
        var order=Path.Combine(p,"collection_order_maintenance.json");
        const string original="""{"collections":{"123":{},"456":{},"323456789":{}}}""";
        File.WriteAllText(order,original);
        bool Stale(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        using var db=new Store(dbFile);
        var initial=db.PreviewMigration(input);
        // Deliberately invalid, invented non-business files. The reader must not need access to them.
        using var noProfile=new FileStream(Path.Combine(m,"login.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var noStartup=new FileStream(Path.Combine(p,"autostart.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var before=db.AuditMigration(input);
        check(initial.Fingerprint==db.PreviewMigration(input).Fingerprint&&initial.Files.All(f=>!f.Name.Contains("login")&&!f.Name.Contains("autostart")),
            "08-47.02 非业务登录与自启夹具不可读不影响白名单指纹");
        check(before.Summary.NotImported>0&&before.Summary.Ledgers.Single(x=>x.Kind=="排序").SourceOnly==3&&db.MigrationLedger().Count==0,
            "40-16 未合并时审计只列源独有，不写原账");
        db.CommitMigration(input,db.PreviewMigration(input).Fingerprint);
        using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dbFile,Pooling=false}.ToString());
        c.Open();
        object? Sql(string sql){using var cmd=c.CreateCommand();cmd.CommandText=sql;return cmd.ExecuteScalar();}
        var tables=Sql("SELECT count(*) FROM sqlite_master");
        var first=db.AuditMigration(input);
        var projection=JsonSerializer.Serialize(new{shows=db.Shows(),history=db.MigrationHistory(),ledger=db.MigrationLedger(),semantics=db.MigrationSemantics(),events=db.Events()});
        check(!projection.Contains("PRIVATE-START")&&!projection.Contains("PRIVATE-PROFILE")&&db.Control().Intent=="stopped"&&first.Summary.Local is {Jobs:0,LocalSubmissions:0,Intakes:0,Renders:0},
            "08-47.02 夹具内嵌非业务字段不进入隔离账、不产生启动意图或工作");
        check(Equals(tables,Sql("SELECT count(*) FROM sqlite_master"))&&db.Events().Count==1&&first.Summary.Ledgers.Length==31
            &&first.Summary.Ledgers.Single(x=>x.Kind=="计划").Coverage=="明确空账"
            &&first.Summary.Ledgers.Single(x=>x.Kind=="计划番").Coverage=="未覆盖","40-16 空账与未覆盖分类分列且不初始化业务队列");
        check(first.Summary.PendingHistory==2&&first.Summary.SubmittedHistory==1&&first.Summary.Local.SimulatedAccepted==0&&
            first.History.Select(x=>x.Key).SequenceEqual(["#1","#3"]),"40-18 旧流水已提交和未决逐条可查，未折算当前平台受理");
        check(first.Summary.Links.Where(x=>x.Expected>0).All(x=>x.Matched==x.Expected&&x.Missing==0)&&
            first.Summary.Links.Single(x=>x.Group=="孤儿依据").Matched==2,"40-17 凭据、补档、审核和孤儿依据双向键勾稽");
        File.WriteAllText(order,"""{"collections":{"123":{"count":2},"777":{},"323456789":{}}}""");
        var changed=db.AuditMigration(input);
        var sorting=changed.Summary.Ledgers.Single(x=>x.Kind=="排序");
        check(sorting is {Source:3,Target:3,Conflicts:1,Matched:1,SourceOnly:1,TargetOnly:1,Orphans:2}&&changed.Summary.MissingFiles>0
            &&changed.Summary.ReviewBlocked,"40-16 同量不同键识别源缺失、冲突、孤儿、目标独有，不因总数一致放行");
        check(Stale(()=>db.ExportMigrationAudit(input,output,first.Fingerprint))&&!Directory.Exists(output),"40-20 副本变化阻断旧报告，不留输出");
        File.WriteAllText(order,original);
        var report=db.ExportMigrationAudit(input,output,first.Fingerprint);
        var json=await File.ReadAllTextAsync(report);
        var summary=JsonSerializer.Deserialize<MigrationAuditSummary>(json)!;
        check(summary.Fingerprint==first.Fingerprint&&summary.Ledgers.Length==31&&summary.ReviewPending==2&&
            !new[]{"PRIVATE","HiddenTitle","987654321","323456789","pipeline_state","路径","#1","Findings","\\",root}.Any(json.Contains),
            "40-19 可分发摘要仅含固定分类、计数与复核指纹，不含名称路径账号稿号");
        check(File.ReadAllText(db.ExportMigrationAudit(input,output,first.Fingerprint))==json,"40-19 同一快照重复导出字节一致、不覆盖原报告");
        bool protectedInput=false;
        try{db.ExportMigrationAudit(input,Path.Combine(input,"sub"),first.Fingerprint);}catch(IOException){protectedInput=true;}
        check(protectedInput&&!Directory.Exists(Path.Combine(input,"sub")),"40-19 禁止写回隔离来源子目录");
        var row=db.MigrationReviews(input).Items.First();
        db.SetMigrationReview(input,row.Key,row.Fingerprint,true);
        check(Stale(()=>db.ExportMigrationAudit(input,output,first.Fingerprint))&&db.AuditMigration(input).Summary.ReviewConfirmed==1,
            "40-20 逐项复核事件变动要求重新审计");
        var afterReview=db.AuditMigration(input);
        Sql("DELETE FROM migration_semantics WHERE category='旧审核'");
        Sql("DELETE FROM migration_history WHERE idx=1");
        var incomplete=db.AuditMigration(input);
        check(incomplete.Summary.Links.Single(x=>x.Group=="旧审核").Missing==1&&incomplete.Summary.Links.Single(x=>x.Group=="流水补档").Unanchored==1&&
            incomplete.Findings.Any(x=>x.Result=="附账悬空")&&db.MigrationHistory().Count==2,"40-17 原账缺附账、附账无原账分开诊断，不做推测性回填");
        check(Stale(()=>db.ExportMigrationAudit(input,output,afterReview.Fingerprint))&&Directory.GetFiles(output).Length==2,
            "40-20 资料库变化拒绝导出过期结论且不留临时文件");
        Sql("UPDATE migration_ledger SET source='SECRET-DIR' WHERE kind='排序' AND key='123'");
        Sql("INSERT INTO migration_ledger VALUES('SECRET-KIND','KEY','SOURCE','DIGEST','DETAIL',0)");
        Sql("INSERT INTO migration_semantics VALUES('SECRET-GROUP','KEY','DETAIL')");
        var altered=db.AuditMigration(input);
        check(altered.Summary.Ledgers.Single(x=>x.Kind=="排序").Conflicts==1&&altered.Summary.ReviewInvalid==1&&altered.Summary.ReviewBlocked&&
            altered.Summary.Links.Single(x=>x.Group=="孤儿依据").Conflict==1&&
            !JsonSerializer.Serialize(altered).Contains("SECRET"),"40-17 凭据位置漂移、过期复核与非白名单分类不外泄");
        foreach(var k in new[]{"tracking","download","upload"})db.SetPermission("PRIVATE123",k,true);
        db.StartDrill();
        check(Stale(()=>db.AuditMigration(input)),"40-18 队列运行时拒绝审计");
        var generation=db.Control().Generation;
        var intent=db.BeginOfflineSubmission("PRIVATE-ACCOUNT","PRIVATE123",1,1,"v1",generation);
        db.AcceptOfflineReceipt(intent.Attempt,987654321,"BV1234567890",DateTimeOffset.UtcNow,generation);
        db.Stop();
        var mixed=db.AuditMigration(input);
        check(mixed.Summary.Local.SimulatedAccepted==1&&mixed.Summary.SubmittedHistory==1&&mixed.Summary.Local.Jobs==0
            &&!File.ReadAllText(db.ExportMigrationAudit(input,output,mixed.Fingerprint)).Contains("PRIVATE"),"40-18 独立统计本机模拟回执，旧稿不提升受理数");
        Sql("UPDATE offline_submissions SET aid=987654320");
        check(Stale(()=>db.ExportMigrationAudit(input,output,mixed.Fingerprint)),"40-20 同状态回执身份改变也须重审");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        bool cancelled=false;
        try{db.ExportMigrationAudit(input,output,mixed.Fingerprint,cancel.Token);}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&!Directory.GetFiles(output,"*.partial").Any()&&File.ReadAllText(state)==data,"40-20 取消导出不发布半份文件，不修改来源");
    }
}
