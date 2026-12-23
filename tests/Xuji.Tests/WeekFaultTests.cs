using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class WeekFaultTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        using var sample=new WeekSandbox(temp,fixture,false);
        var db=sample.Db;
        void Test(bool ok,string message)=>check(ok,"整周回滚 · "+message);

        // Only touch the newly created sandbox. Each trigger requires committed-looking
        // work on the other title IN the transaction; a preflight rejection is not a pass.
        using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=sample.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        observer.Open();
        bool Aborted(string condition,Action action){
            var events=db.Events().ToArray();
            var control=db.Control();
            var sheet=sample.Board();
            using var command=observer.CreateCommand();
            command.CommandText="CREATE TRIGGER week_midway "+condition+
                " BEGIN SELECT RAISE(ABORT,'WEEK_SECOND_SHOW'); END";
            command.ExecuteNonQuery();
            bool stopped=false;
            try{action();}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19&&ex.Message.Contains("WEEK_SECOND_SHOW")){
                stopped=true;
            }finally{
                command.CommandText="DROP TRIGGER week_midway";
                command.ExecuteNonQuery();
            }
            return stopped&&control==db.Control()&&events.SequenceEqual(db.Events())&&sheet.Stamp==sample.Board().Stamp;
        }
        var initial=sample.Board();
        Test(Aborted("""
            BEFORE INSERT ON bangumi_binding WHEN NEW.show_id='WeekB40'
            AND EXISTS(SELECT 1 FROM bangumi_binding WHERE show_id='WeekA40' AND subject=400001)
            """,()=>db.BindWeek(initial,initial.Rows))&&db.BangumiFor(a)==null&&db.BangumiFor(b)==null,
            "第二部关联中断，第一部的归属和关联事件一起撤回");
        Test(db.BindWeek(initial,initial.Rows)==2&&db.BangumiFor(a)==400001&&db.BangumiFor(b)==400002,
            "清除关联故障后重试，两个条目各归属一部且不互换");

        db.SourceProviders(); // create the empty source table before installing the sentinel
        var preview=sample.Preview();
        Test(Aborted("""
            BEFORE INSERT ON source_page WHEN NEW.show='WeekB40'
            AND (SELECT count(*) FROM source_page WHERE show='WeekA40' AND chosen<>'' AND revision LIKE 'map:%')=3
            """,()=>db.ApplyWeek(preview))&&new[]{a,b}.All(id=>db.SourceCandidates(id,1).Length==0&&
                db.SourceRoutes(id,1).Length==0&&db.SweepHistory(id,1).Length==0),
            "第一部三源已映射后第二部写入故障，候选、线路、历史和事件均无残留");
        Test(db.ApplyWeek(preview)==6&&new[]{a,b}.All(id=>db.SweepHistory(id,1).Single().Mapped==3)&&
            db.SourceRoutes(a,1).Length==5&&db.SourceRoutes(b,1).Length==4,
            "重试双番写入，九个番集与两笔映射历史不重复");

        db.StartDrill();
        var schedule=sample.Preview();
        Test(Aborted("""
            BEFORE INSERT ON shelf_schedule WHEN NEW.show='WeekB40'
            AND (SELECT count(*) FROM shelf_schedule WHERE show='WeekA40' AND state='等待')=3
            """,()=>db.ArmWeek(schedule,18,30))&&db.ShelfSchedules().Length==0&&
            new[]{a,b}.All(id=>db.SweepHistory(id,1).Single().Action=="写入联搜"),
            "第二部排期故障，第一部三条计划及观察历史回滚，原联搜记录保留");
        var ids=db.ArmWeek(schedule,18,30);
        var active=sample.Board();
        Test(ids.Distinct().Count()==6&&active.Rows.All(r=>r.Waiting==3)&&
            new[]{a,b}.All(id=>db.SweepHistory(id,1).Count(h=>h.Action=="登记观察")==1),
            "整周排期重试只生成六条计划和两笔登记历史");
        Test(Aborted("""
            BEFORE UPDATE OF state ON shelf_schedule WHEN NEW.state='已撤销'
            AND (SELECT count(*) FROM shelf_schedule WHERE show<>NEW.show AND state='已撤销')=3
            """,()=>db.CancelWeek(active,active.Rows))&&db.ShelfSchedules().Length==6&&
            db.ShelfSchedules().All(p=>ids.Contains(p.Id)&&p.State=="等待"),
            "第二部撤销受阻，六条计划保持原编号与等待状态，未留下撤销事件");
        Test(db.CancelWeek(active,active.Rows)==6&&db.ShelfSchedules().All(p=>p.State=="已撤销"),
            "解除故障重试后完整撤销六条计划，未删除计划记录");
        db.Stop();
        using var reopened=new Store(sample.Database);
        Test(reopened.Control().Intent=="stopped"&&reopened.ShelfSchedules().Length==6&&
            reopened.ShelfSchedules().All(p=>p.State=="已撤销")&&
            new[]{a,b}.All(id=>reopened.SweepHistory(id,1).Length==2)&&
            reopened.Shows().All(s=>s.Tracking&&!s.Download&&!s.Upload)&&
            reopened.Inbox().Count==0&&reopened.Intakes().Count==0&&reopened.Submissions().Count==0,
            "重开后只保留成功批次，不恢复观察、不产生收件或模拟提交");
    }
}
