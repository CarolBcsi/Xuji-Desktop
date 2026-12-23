using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SeasonQueueTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"05-29 队列 "+name);
        static bool Denied(Action run){
            try{run();return false;}
            catch(InvalidOperationException){return true;}
        }
        string NewDb()=>Path.Combine(temp,"queue-"+Guid.NewGuid().ToString("N")+".db");
        static object? Sql(string path,string sql){
            using var other=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path+".simulated-platform.db",Mode=SqliteOpenMode.ReadWrite}.ToString());
            other.Open();
            using var c=other.CreateCommand();c.CommandText=sql;
            return c.ExecuteScalar();
        }
        static SeasonRepairInput Fixture()=>SeasonRepair.DreamFixture(DateTimeOffset.UtcNow);
        var db=NewDb();
        var x=Fixture();
        var snap=x.Snapshot;
        using(var store=new Store(db)){
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{OfflineVerified=false})),"确认时旧 ID 未核实禁止重建");
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{PageCount=2})),"目录缺页阻断");
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{Permission=new(true,true,false)})),"缺少三开不登记");
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{Aliases=["名称变化"]})),"二次核对发现别名变化不沿用旧预览");
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{QuotaHold=true})),"限额阻断建单");
            Test(Denied(()=>store.QueueSeasonRepair(x,()=>x with{Snapshot=snap with{Collection="9999"}})),"旧合集与档案身份不符拦截");
            var id=store.QueueSeasonRepair(x,Fixture);
            Test(store.QueueSeasonRepair(x,Fixture)==id&&store.SeasonRepairs().Count==1,"同一计划重复点击只入队一次");
            Test(!store.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&!File.Exists(db+".simulated-platform.db"),"停止状态不访问模拟平台");
            store.StartDrill();store.SetScopePaused("upload","",true);
            Test(!store.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&store.SeasonRepairs().Single().Verified==0,"暂停上传时不写合集");
            store.SetScopePaused("upload","",false);
            try{
                store.RepairStep(DateTimeOffset.UtcNow,()=>throw new OperationCanceledException());
                throw new Exception("没有触发远端提交后的中断");
            }catch(OperationCanceledException){}
            Test(store.SeasonRepairs().Single().Verified==0&&(string?)Sql(db,"SELECT members FROM dream_album")=="[7001]",
                "远端提交后中断，本地不报成功且不创建空集");
        }
        using(var s=new Store(db)){
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.SeasonRepairs().Single() is {Verified:1,Target:"8000001"}&&
                (long?)Sql(db,"SELECT count(*) FROM events WHERE kind='DREAM_ORDER_COMMIT'")==1,"重启先读回已提交旧稿，不重复写");
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&(string?)Sql(db,"SELECT members FROM dream_album")=="[7001,7002]","第二步仅增加第二集");
            var generation=s.Control().Generation;
            s.Stop();
            Test(!s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.SeasonRepairs().Single().Verified==2,"半途停机不再回填");
            s.StartDrill();
            Test(!s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow,generation),"停止并重开不接受旧代次领取");
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&(string?)Sql(db,"SELECT members FROM dream_album")=="[7001,7002,7003]","旧稿一至三核实后才可补新集");
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.SeasonRepairs().Single() is {State:"待终核",Verified:4},"写入第四集不等于终核通过");
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.SeasonRepairs().Single().State=="回读一致","独立平台重开核实目标、成员与顺序");
            Test(!s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.Submissions().Count==0&&s.Shows().Count==0,"结案不重复执行且不建投稿或番库绑定");
            s.Stop();
        }
        var unique=x with{Media=null,Executable=false,Total=1,Directory=[new("9070","梦境","dream",1,"存量名称")],
            Snapshot=snap with{Collection="9070",Archives=snap.Archives.Select(a=>a.Episode==2?a with{State="locked"}:a).ToArray()}};
        db=NewDb();
        using(var s=new Store(db)){
            var conflict=unique with{Total=2,Directory=[unique.Directory[0],new("9071","梦境","dream",1,"存量名称")]};
            Test(Denied(()=>s.QueueSeasonRepair(conflict,()=>conflict)),"替代候选不唯一拒绝");
            s.QueueSeasonRepair(unique,()=>unique);s.StartDrill();
            s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            Sql(db,"UPDATE dream_album SET cover=X'01020304'");
            for(int i=0;i<3;i++)s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            Test((string?)Sql(db,"SELECT hex(cover) FROM dream_album")=="01020304","存量封面在回填过程中不被替换");
            Test(s.SeasonRepairs().Single() is {Target:"9070",State:"回读一致"}&&
                (string?)Sql(db,"SELECT members FROM dream_album")=="[7001,7003,7004]","直接重绑唯一候选且不补锁定旧稿");
            Test((string?)Sql(db,"SELECT title FROM dream_album")=="存量名称","重绑保持原有标题");
        }
        db=NewDb();
        using(var s=new Store(db)){
            s.QueueSeasonRepair(x,Fixture);s.StartDrill();
            for(int i=0;i<4;i++)s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            Sql(db,"UPDATE dream_album SET members='[7002,7001,7003,7004]'");
            s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            var held=s.SeasonRepairs().Single();
            Test(held.State=="待核实"&&!s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow),"终核顺序变化阻断结案且不自动覆盖");
            Sql(db,"UPDATE dream_album SET members='[7001,7002,7003,7004]'");
            s.RetrySeasonRepair(held,x,Fixture);
            Test(Denied(()=>s.RetrySeasonRepair(held,x,Fixture)),"拒绝过期的人工恢复确认");
            Test(s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow)&&s.SeasonRepairs().Single().State=="回读一致","人工核实后只读终核");
        }
        db=NewDb();
        using(var s=new Store(db))
        {
            s.QueueSeasonRepair(x,Fixture);s.StartDrill();
            s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            Sql(db,"UPDATE dream_directory SET snapshot=REPLACE(snapshot,'\"OfflineVerified\":true','\"OfflineVerified\":false')");
            s.ProcessNextSeasonRepair(DateTimeOffset.UtcNow);
            Test(s.SeasonRepairs().Single() is {State:"待核实",Verified:1}&&(string?)Sql(db,"SELECT members FROM dream_album")=="[7001]",
                "回填期间目录离线证据变化则保留已核旧稿，停止后续写入");
        }
        db=NewDb();
        using(var s=new Store(db))
        using(var owner=new Store(db)){
            s.QueueSeasonRepair(x,Fixture);s.StartDrill();
            var clock=DateTimeOffset.UtcNow;
            owner.WithCollectionPage(snap.Account,()=>{
                s.ProcessNextSeasonRepair(clock);
                Test(s.SeasonRepairs().Single() is {State:"延期",Retries:1,Verified:0}&&!s.ProcessNextSeasonRepair(clock.AddSeconds(4)),
                    "同账号页面占用延期，未到期不重试");
                return true;
            });
            Test(s.ProcessNextSeasonRepair(clock.AddSeconds(5))&&s.SeasonRepairs().Single() is {Verified:1,Retries:0},
                "到期释放后重试并清除退避");
            owner.WithCollectionPage(snap.Account,()=>{
                foreach(int elapsed in new[]{6,11,21,41,81})s.ProcessNextSeasonRepair(clock.AddSeconds(elapsed));
                return true;
            });
            Test(s.SeasonRepairs().Single() is {State:"待核实",Verified:1,Retries:5},"占用连续超过上限转人工，不误报成功");
        }
    }
}
