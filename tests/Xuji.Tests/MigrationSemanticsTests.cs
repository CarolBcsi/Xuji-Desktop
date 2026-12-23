using Xuji.Core;
using System.Text.Json;
using Microsoft.Data.Sqlite;

static class MigrationSemanticsTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"semantics-"+Guid.NewGuid().ToString("N"))).FullName;
        var m=Directory.CreateDirectory(Path.Combine(root,"02-追番监控")).FullName;
        var p=Directory.CreateDirectory(Path.Combine(root,"01-B站投稿流水线")).FullName;
        void Put(string name,string text)=>File.WriteAllText(Path.Combine(p,name+".json"),text);
        void Test(bool value,string label)=>check(value,"08-47.02 "+label);
        File.WriteAllText(Path.Combine(m,"monitor_map.json"),"""{"items":[{"id":"a","site":"甲","seasonId":234,"enabled":true,"downloadEnabled":true,"uploadEnabled":true,"seasonUnbound":[{"id":"123"}]}]}""");
        File.WriteAllText(Path.Combine(m,"下载名单.json"),"""{"items":[{"id":"a","enabled":true}]}""");
        File.WriteAllText(Path.Combine(m,"upload_rules.json"),"""{"skip":["甲"]}""");
        const string pipe="""
            {"items":[{"idx":1,"anime":"甲","ep":1,"replacement":{"attempt":1,"kind":"locked","reason":"版权 PRIVATE","tail":"PRIVATE/快速上传.mp4","active":true}},
                      {"idx":2,"anime":"甲","ep":2,"replacement":{"attempt":2,"kind":"rejected","maxAttempts":3,"tail":"审核.mp4"}},
                      {"idx":3,"anime":"甲","ep":3,"replacement":{"attempt":3,"tail":"PRIVATE.mp4"}}],
             "resolved":[{"idx":10,"anime":"甲","reason":"RESOLVE_REPLACEMENT_SETTLED","item":{"replacement":{"tail":"新长审核.mp4","maxRetries":2}}}]}
            """;
        Put("pipeline_state",pipe);
        Put("episode_giveup","""{"episodes":[{"idx":1,"ep":1,"reason":"PRIVATE","limit":3}]}""");
        Put("anime_giveup","""{"anime":[{"seasonId":234,"reason":"PRIVATE"}]}""");
        Put("replacement_scan","""{"rows":[{"idx":10,"decision":{"code":"REPLACEMENT_ALREADY_ACTIVE"},"state":-4}]}""");
        Put("replacement_download_requests","""{"requests":[{"idx":2,"tail":"审核.mp4","kind":"rejected","reason":"PRIVATE"}]}""");
        Put("collection_order_maintenance","""{"collections":{"123":{},"567":{}}}""");
        var dbFile=Path.Combine(temp,"semantic-"+Guid.NewGuid().ToString("N")+".db");
        using var db=new Store(dbFile);
        var a=db.PreviewMigration(root);
        string Text(string group,string key)=>a.Semantics.Single(x=>x.Group==group&&x.Key==key).Detail;
        Test(db.MigrationSemantics().Count==0&&a.SemanticAdded>0,"预检独立附账无写入");
        Test(Text("权限依据","a").Contains("排除规则 命中")&&Text("权限依据","a").Contains("上传 否"),"显示原始请求与有效排除");
        Test(Text("流水补档","#1").Contains("短版（锁定）")&&Text("流水补档","#1").Contains("上限未载明"),"锁定短版不从次数推断上限");
        Test(Text("流水补档","#2").Contains("较长")&&Text("流水补档","#2").Contains("尝试上限 3"),"显式尝试上限与档位分离");
        Test(Text("流水补档","#3").Contains("未识别")&&!JsonSerializer.Serialize(a).Contains("PRIVATE"),"未知尾段和原因不泄漏原文或路径");
        Test(Text("旧历史处置","#10").Contains("最长")&&Text("旧历史处置","#10").Contains("重试上限 2"),"历史内嵌旧稿单列");
        Test(Text("孤儿依据","补档审核/#10").Contains("处置账同索引")&&Text("旧补档审核","#10").Contains("补档在途"),"处置同索引不自动归并");
        Test(Text("孤儿依据","排序/123").Contains("有解绑记录")&&Text("孤儿依据","排序/567").Contains("未见解绑记录"),"解绑证据与未知失联分列");
        Test(Text("旧弃集","#1").Contains("仅单集")&&a.Semantics.Single(x=>x.Group=="旧弃番").Detail.Contains("整番"),"弃番弃集作用域不互换");
        db.CommitMigration(root,a.Fingerprint);
        using var reopened=new Store(dbFile);
        var rows=reopened.MigrationSemantics();
        Test(rows.Count==a.SemanticAdded&&reopened.Jobs().Count==0&&reopened.Submissions().Count==0&&!reopened.Shows().Single().Upload,"重开可查不扩大权限且无投稿任务");
        var next=db.PreviewMigration(root);
        Test(next.Semantics.All(x=>x.Result=="相同")&&next.Added==0,"附账重跑幂等");
        Put("pipeline_state",pipe.Replace("审核.mp4","审核2.mp4"));
        var changed=db.PreviewMigration(root);
        Test(changed.SemanticConflicts>=2&&db.CommitMigration(root,changed.Fingerprint).SemanticAdded==0&&db.MigrationSemantics().SequenceEqual(rows),"补档档位漂移冲突不覆盖");
        Put("pipeline_state",pipe);
        Put("anime_giveup","""{"anime":[]}""");
        Test(db.PreviewMigration(root).Semantics.Any(x=>x.Group=="旧弃番"&&x.Result=="目标独有"),"源账缺项不删目标语义");
        using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dbFile,Pooling=false}.ToString());
        c.Open();
        void Sql(string text){using var cmd=c.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();}
        Sql("DELETE FROM migration_semantics");
        var backfill=db.PreviewMigration(root);
        Test(backfill.Added==0&&backfill.SemanticAdded>0,"原账不变允许仅补附表");
        Sql("CREATE TRIGGER deny_semantics BEFORE INSERT ON migration_semantics WHEN NEW.key='#2' BEGIN SELECT RAISE(ABORT,'synthetic'); END;");
        bool interrupted=false;
        try{db.CommitMigration(root,backfill.Fingerprint);}catch(SqliteException){interrupted=true;}
        Test(interrupted&&db.MigrationSemantics().Count==0,"附表插入中断整批回滚");
        Sql("DROP TRIGGER deny_semantics");
        db.CommitMigration(root,backfill.Fingerprint);
        bool invalid=false;
        try{db.CommitMigration(root,backfill.Fingerprint);}catch(InvalidOperationException){invalid=true;}
        Test(invalid&&db.MigrationSemantics().Count==backfill.SemanticAdded,"附表变化使旧指纹失效");
    }
}
