using Xuji.Core;
using Microsoft.Data.Sqlite;

static class MigrationReviewTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"review-import-"+Guid.NewGuid().ToString("N"))).FullName;
        var monitor=Directory.CreateDirectory(Path.Combine(root,"02-追番监控")).FullName;
        var pipeline=Directory.CreateDirectory(Path.Combine(root,"01-B站投稿流水线")).FullName;
        var path=Path.Combine(root,"isolated.db");
        void Test(bool ok,string label)=>check(ok,"08-47.02 逐项复核 "+label);
        bool Denied(Action work){
            try{work();return false;}catch(InvalidOperationException){return true;}
        }
        using var db=new Store(path);
        var map=Path.Combine(monitor,"monitor_map.json");
        var order=Path.Combine(pipeline,"collection_order_maintenance.json");
        const string ordering="""{"collections":{"123":{},"567":{},"234":{}}}""";
        File.WriteAllText(map,"""{"items":[{"id":"a","site":"甲","seasonId":234,"seasonUnbound":[{"id":"123"}]}]}""");
        File.WriteAllText(order,ordering);
        File.WriteAllText(Path.Combine(pipeline,"pipeline_state.json"),"""{"items":[{"idx":1,"anime":"甲","ep":1}],"resolved":[{"idx":99,"anime":"甲"}]}""");
        File.WriteAllText(Path.Combine(pipeline,"collection_binding_apply.json"),"""{"rows":[{"idx":99}],"appliedRows":[]}""");
        Test(db.MigrationReviews().Items.Length==0&&db.MigrationReviews(root).Block!=""&&db.Events().Count==0,"空库未合并不自动留档");
        db.CommitMigration(root,db.PreviewMigration(root).Fingerprint);
        var facts=db.MigrationLedger();
        var original=db.MigrationSemantics();
        var local=db.MigrationReviews();
        Test(local.Items.Length==4&&local.Items.All(x=>x.Fingerprint=="")&&local.Pending==4&&local.Confirmed==0,"本机可查但不凭本机摘要直接签收");
        var board=db.MigrationReviews(root);
        var a=board.Items.Single(x=>x.Key=="排序/123");
        var b=board.Items.Single(x=>x.Key=="排序/567");
        Test(board.Block==""&&board.Filter(kind:"排序").Count()==2&&board.Filter(reason:a.Reason,state:"待复核",search:"123").Single()==a,
            "按分类、依据、进度和编号组合筛选");
        Test(a.Reason.Contains("有解绑记录")&&b.Reason.Contains("未见解绑记录")&&board.Filter(search:"处置账同索引").Count()==1,
            "交叉索引与解绑证据可区分");
        Test(Denied(()=>db.SetMigrationReview(root,"排序/234",a.Fingerprint,true))&&Denied(()=>db.SetMigrationReview(root,b.Key,a.Fingerprint,true)),
            "非孤儿、跨条目挪用指纹拒绝");
        Test(Denied(()=>db.SetMigrationReview(root,a.Key,a.Fingerprint,false))&&db.Events().Count==1,"未确认不可撤回且无虚假事件");
        var one=db.SetMigrationReview(root,a.Key,a.Fingerprint,true);
        var held=one.Items.Single(x=>x.Key==a.Key);
        Test(one.Confirmed==1&&one.Pending==3&&held.Reviewed&&held.Events.Single().Keep&&db.Events().Count(x=>x.Kind=="MIGRATION_REVIEW")==1,
            "每次只保留单条隔离并写复核事件");
        using(var second=new Store(path)){
            var current=second.MigrationReviews();
            Test(current.Confirmed==1&&current.Filter(state:"保留隔离").Single().Key==a.Key,"独立连接重开保留进度");
            Test(Denied(()=>second.SetMigrationReview(root,a.Key,a.Fingerprint,false))&&Denied(()=>second.SetMigrationReview(root,a.Key,held.Fingerprint,true)),
                "阻断旧窗口、重复签收");
        }
        var undone=db.SetMigrationReview(root,a.Key,held.Fingerprint,false);
        Test(undone.Confirmed==0&&undone.Items.Single(x=>x.Key==a.Key).Events.Select(x=>x.Keep).SequenceEqual([true,false])&&
            Denied(()=>db.SetMigrationReview(root,a.Key,a.Fingerprint,true)),"撤回保留两次凭据且防状态回跳");
        File.AppendAllText(order," ");
        Test(Denied(()=>db.SetMigrationReview(root,b.Key,b.Fingerprint,true)),"副本仅字节变化也阻断原确认");
        File.WriteAllText(order,ordering.Replace("\"123\":{}","\"123\":{\"count\":2}"));
        Test(db.MigrationReviews(root).Block.Contains("冲突")&&Denied(()=>db.SetMigrationReview(root,b.Key,b.Fingerprint,true)),"迁移账冲突时不可确认其他条目");
        File.WriteAllText(order,"""{"collections":{"123":{},"234":{}}}""");
        Test(db.MigrationReviews(root).Block.Contains("未覆盖")&&Denied(()=>db.SetMigrationReview(root,b.Key,b.Fingerprint,true)),"缺失来源不可签收");
        File.WriteAllText(order,ordering);
        db.StartDrill();
        Test(Denied(()=>db.SetMigrationReview(root,b.Key,b.Fingerprint,true)),"运行状态禁止签收");
        db.Stop();
        Test(Denied(()=>db.SetMigrationReview(root,b.Key,b.Fingerprint,true)),"停止换代令旧预检失效");
        var fresh=db.MigrationReviews(root).Items.Single(x=>x.Key==a.Key);
        using var cts=new CancellationTokenSource();cts.Cancel();
        bool cancelled=false;
        try{db.SetMigrationReview(root,a.Key,fresh.Fingerprint,true,cts.Token);}catch(OperationCanceledException){cancelled=true;}
        Test(cancelled&&db.MigrationReviews().Confirmed==0,"取消不增加确认");
        using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        c.Open();
        void Sql(string text){using var cmd=c.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();}
        Sql("CREATE TRIGGER abort_review BEFORE INSERT ON events WHEN NEW.kind='MIGRATION_REVIEW' BEGIN SELECT RAISE(ABORT,'synthetic'); END;");
        bool interrupted=false;
        try{db.SetMigrationReview(root,a.Key,fresh.Fingerprint,true);}catch(SqliteException){interrupted=true;}
        Sql("DROP TRIGGER abort_review");
        Test(interrupted&&db.MigrationReviews().Items.Single(x=>x.Key==a.Key).Events.Length==2,"审计写入中断连同确认记录整批回滚");
        db.SetMigrationReview(root,a.Key,fresh.Fingerprint,true);
        Test(db.MigrationLedger().SequenceEqual(facts)&&db.MigrationSemantics().SequenceEqual(original)&&db.PreviewMigration(root).Added==0&&
            db.Shows().All(x=>!x.Upload&&!x.Tracking&&!x.Download)&&db.Jobs().Count==0&&db.Submissions().Count==0,"不归并、不授权、不建任务，不影响迁移重跑");
        Sql("UPDATE migration_semantics SET detail='changed' WHERE category='孤儿依据' AND key='排序/123'");
        Test(db.MigrationReviews().Invalid==1&&db.MigrationReviews().Confirmed==0&&db.MigrationReviews(root).Block!="","已确认依据漂移停止计入进度");
        Sql("DELETE FROM migration_ledger WHERE kind='排序' AND key='567'");
        Test(db.MigrationReviews().Items.Single(x=>x.Key==b.Key).Block.Contains("缺少"),"附表孤立记录不隐藏、不误签");
    }
}
