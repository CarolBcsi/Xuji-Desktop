using Xuji.Core;
using System.Text.Json;

static class LedgerMigrationTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string msg)=>check(ok,"08-47 业务账 "+msg);
        var root=Directory.CreateDirectory(Path.Combine(temp,"ledger")).FullName;
        var p=Directory.CreateDirectory(Path.Combine(root,"01-B站投稿流水线")).FullName;
        var m=Directory.CreateDirectory(Path.Combine(root,"02-追番监控")).FullName;
        void Put(string name,string data)=>File.WriteAllText(Path.Combine(p,name+".json"),data);
        File.WriteAllText(Path.Combine(m,"monitor_map.json"),"""{"items":[{"id":"X","site":"甲","seasonId":100}]}""");
        Put("pipeline_state","""{"items":[{"idx":1,"ep":2,"anime":"甲"}]}""");
        Put("plan","""{"plan":[{"seasonId":100,"ep":2,"src":"private-path"}]}""");
        Put("upload_continuation","""{"armed":true,"token":"never-copy","remaining":3}""");
        Put("upload_throttle","""{"day":"2026-08-10","consecutive":2,"stopped":true}""");
        Put("collection_binding_apply","""{"rows":[{"idx":1,"seasonId":100}],"appliedRows":[{"idx":1,"after":{"seasonId":100}}]}""");
        Put("collection_order_maintenance","""{"collections":{"100":{"lastStatus":"already-sorted"}}}""");
        Put("archive_delete_ledger","""{"deleted":[]}""");
        Put("output_cleanup_report","""{"rows":[{"idx":99,"delete":true}]}""");
        Directory.CreateDirectory(Path.Combine(p,"upload_attempts"));
        Put("upload_attempts/hidden-name","""{"identity":{"idx":1,"seasonId":100,"ep":5},"status":"accepted","token":"never-copy"}""");
        File.WriteAllText(Path.Combine(m,"publication_verification.json"),"""{"rows":[{"idx":1,"status":"visible","aid":12}]}""");
        var file=Path.Combine(temp,"ledger.db");
        using var db=new Store(file);
        var a=db.PreviewMigration(root);
        Test(a.Ledgers.Length==10&&a.Ledgers.Sum(c=>c.New)==9&&db.MigrationLedger().Count==0,"分类预检不写入，空账与缺失区分");
        Test(a.Orphans==2&&a.Ledgers.Single(x=>x.Kind=="投稿尝试").Orphans==1,"孤儿索引和集号串集不归入正常匹配");
        Put("upload_throttle","""{"consecutive":4}""");
        bool Reject(Action work){
            try{work();return false;}catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){return true;}
        }
        Test(Reject(()=>db.CommitMigration(root,a.Fingerprint))&&db.Shows().Count==0,"扩展账变化使预检失效");
        var r=db.CommitMigration(root,db.PreviewMigration(root).Fingerprint);
        var rows=db.MigrationLedger();
        var json=JsonSerializer.Serialize(new{rows,r});
        Test(!new[]{"never-copy","private-path","hidden-name","armed"}.Any(json.Contains),"不存续传令牌、启动意图、路径和尝试文件名");
        Test(rows.Count==9&&rows.All(x=>x.Detail.Contains("待核实"))&&db.Control().Intent=="stopped"&&db.Jobs().Count==0,"所有历史状态隔离，不启动或排队");
        Test(rows.Single(x=>x.Kind=="审核").Detail.Contains("visible")&&db.Submissions().Count==0,"旧审核只作证据不当作发布");
        Test(r.Ledgers.All(x=>x.Source==x.Target)&&db.PreviewMigration(root).Added==0,"各类别重跑零新增");
        Put("upload_throttle","""{"consecutive":9}""");
        var conflict=db.PreviewMigration(root);
        Test(conflict.Conflicts==1&&db.CommitMigration(root,conflict.Fingerprint).Added==0&&db.MigrationLedger().SequenceEqual(rows),"限额冲突保留原账");
        File.Delete(Path.Combine(p,"plan.json"));
        Test(db.PreviewMigration(root).Differences.Any(x=>x.Group=="计划"&&x.Result=="目标独有"),"副本缺项不删除目标");
        Put("plan","""{"plan":[{"seasonId":100,"ep":2},{"seasonId":100,"ep":"2.0"}]}""");
        Test(Reject(()=>db.PreviewMigration(root)),"等价集号重复禁止静默覆盖");
        Put("plan","""{"plan":[],"plan":[]}""");
        Test(Reject(()=>db.PreviewMigration(root)),"属性重复拒绝");
        Put("plan","""{"plan":[null]}""");
        Test(Reject(()=>db.PreviewMigration(root))&&db.MigrationLedger().SequenceEqual(rows),"坏行不入库");
    }
}
