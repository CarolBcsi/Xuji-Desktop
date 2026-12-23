using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class HealthLegacyTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"日报兼容 · "+label);
        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        db.ApplyWeek(w.Preview());
        const string a="WeekA40",b="WeekB40";
        string Detail(string show)=>w.FileFor((show==a?"400001":"400002")+"-fsdm-detail.json");
        long Arm(string show){
            var hit=db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
            var path=Detail(show);
            var digest=Store.PackDigest(db.PreviewPack(hit,path,"主线",0));
            return db.ArmShelf(hit,path,"主线",0,0,19,35,db.Control().Generation,digest);
        }
        var day=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        db.StartDrill();
        var cancelled=Arm(a);
        if(!db.CancelShelf(cancelled))throw new InvalidOperationException("撤销夹具失败");
        var expired=Arm(b);
        db.Stop();
        db.StartDrill();
        var broken=Arm(a);
        var waiting=Arm(b);
        long generation=db.Control().Generation;
        File.WriteAllText(Detail(a),"{");
        if(!db.PollShelf(day,generation))throw new InvalidOperationException("未构造失败计划");
        db.Dispose();

        // Remove the new checkpoint table only in this fresh synthetic sandbox.
        using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=w.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        sql.Open();
        long Count(string query){
            using var cmd=sql.CreateCommand();
            cmd.CommandText=query;
            return (long)cmd.ExecuteScalar()!;
        }
        using(var cmd=sql.CreateCommand()){
            cmd.CommandText="DROP TABLE shelf_health";
            cmd.ExecuteNonQuery();
        }
        bool Exists()=>Count("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='shelf_health'")!=0;
        using var store=new Store(w.Database);
        var events=store.Events();
        var before=store.ReadHealth();
        ShelfHealth History(long id)=>before.Rows.Single(x=>x.Id==id);
        Test(!Exists()&&before.Rows.Length==4&&store.Events().SequenceEqual(events)&&
             History(waiting) is {State:"等待",Result:"未检查",Current:"未知",Checked:null,Trusted:null,Next:not null},
             "无日报表的在途库重开只读，未检查不补造为无新增");
        Test(History(broken) is {State:"待复核",Result:"待复核",Trusted:null,Episodes.Length:0,CanRepair:false}&&
             History(cancelled) is {State:"已撤销",Next:null}&&History(expired) is {State:"已失效",Next:null},
             "旧故障、撤销与过期记录各自保留，不借登记基线充当可信证据");
        var csv=w.FileFor("legacy.csv");
        Store.ExportHealth(csv,before.Rows);
        var rows=File.ReadAllLines(csv).Skip(1).Select(line=>line.Split(',')).ToArray();
        Test(rows.Length==4&&rows.All(x=>x.Length==11&&x[7]=="未知"&&x[9]=="未知")&&
             rows.Single(x=>x[0]==broken.ToString())[3]=="待复核"&&!Exists(),
             "可导出无检查点历史，未知值不写零，导出不升级库");
        File.Copy(w.FileFor("400002-fsdm-update.json"),Detail(b),true);
        Test(store.PollShelf(day,generation)&&Exists()&&Count("SELECT count(*) FROM shelf_health")==1&&
             store.ReadHealth().Rows.Single(x=>x.Id==waiting) is {Result:"正常更新"} ok&&
             ok.Trusted==day&&ok.Added.SequenceEqual([5])&&!store.PollShelf(day,generation),
             "首次有效轮询才建表，仅当前计划写入新增第五集");
        File.WriteAllText(Detail(b),"{");
        Test(store.PollShelf(day.AddDays(1),generation)&&store.ReadHealth().Rows.Single(x=>x.Id==waiting) is
             {Result:"待复核",Current:"未知"} bad&&bad.Trusted==day&&bad.Episodes.SequenceEqual([1,2,5])&&
             !store.SourceOptions(b,1).Any(x=>x.Source=="FSDM")&&Count("SELECT count(*) FROM shelf_health")==1,
             "升级后再遇坏页撤出该线路，只保留新端实查过的集号与时间");
        store.Stop();
        File.Copy(w.FileFor("400001-fsdm-update.json"),Detail(a),true);
        var stopped=store.ReadHealth();
        var old=stopped.Rows.Single(x=>x.Id==broken);
        bool denied=false;
        try{store.PreviewRepair(old);}catch(InvalidOperationException){denied=true;}
        Test(denied&&!old.CanRepair&&stopped.Rows.Single(x=>x.Id==waiting).CanRepair&&
             !store.SourceOptions(a,1).Any(x=>x.Source=="FSDM"),
             "同库新旧故障分别判断，旧文件已恢复也不允许盲修");
        store.StartDrill();
        var next=store.Control().Generation;
        Test(next!=generation&&!store.PollShelf(day.AddDays(2),generation)&&!store.PollShelf(day.AddDays(2),next)&&
             store.ReadHealth().Rows.All(x=>x.Next==null&&!x.CanRepair)&&
             store.ShelfSchedules().Where(x=>x.Id==expired||x.Id==cancelled).All(x=>x.Last==null)&&
             store.Jobs().Count==0&&store.Intakes().Count==0&&store.Submissions().Count==0,
             "再次启动不领取撤销、失效或待核旧任务，不生成接收或投稿");
        store.Stop();
    }
}
