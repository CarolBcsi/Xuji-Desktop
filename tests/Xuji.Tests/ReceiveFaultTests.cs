using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ReceiveFaultTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        void Test(bool ok,string label)=>check(ok,"周收件回滚 · "+label);
        using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=s.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        observer.Open();
        long Count(string table){
            using var q=observer.CreateCommand();
            q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$t";
            q.Parameters.AddWithValue("$t",table);
            if((long)q.ExecuteScalar()! == 0)return 0; // lazy DDL may roll back with the first batch
            q.CommandText="SELECT count(*) FROM "+table;
            return (long)q.ExecuteScalar()!;
        }
        bool Interrupted(string whenClause,Action write){
            var events=db.Events().ToArray();
            var inbox=db.Inbox().ToArray();
            var control=db.Control();
            using var cmd=observer.CreateCommand();
            cmd.CommandText="CREATE TRIGGER interrupt_receipt BEFORE INSERT ON events WHEN "+whenClause+
                " BEGIN SELECT RAISE(ABORT,'WEEK_RECEIPT_INTERRUPTED'); END";
            cmd.ExecuteNonQuery();
            bool fired=false;
            try{write();}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19&&ex.Message.Contains("WEEK_RECEIPT_INTERRUPTED")){
                fired=true;
            }finally{
                cmd.CommandText="DROP TRIGGER interrupt_receipt";
                cmd.ExecuteNonQuery();
            }
            return fired&&control==db.Control()&&events.SequenceEqual(db.Events())&&inbox.SequenceEqual(db.Inbox());
        }
        bool NoEnrollment()=>db.WeekIntakeHistory().Length==0&&
            new[]{"local_inbox","arrival_watch","shelf_receipt","week_intake","week_intake_member"}.All(t=>Count(t)==0);

        var preview=s.Preview();
        // Abort only after both titles have been written inside the same transaction.
        Test(Interrupted("""
            NEW.kind='INBOX_ARMED' AND (SELECT count(*) FROM events WHERE kind='INBOX_ARMED')=1
            AND (SELECT count(DISTINCT show_id) FROM local_inbox WHERE state='等待')=2
            """,()=>db.EnrollWeek(preview,["WeekA40"]))&&NoEnrollment(),
            "第二番登记中断，首番、到件保护、线路凭据和事件均未残留");
        Test(Interrupted("NEW.kind='WEEK_INBOX'",()=>db.EnrollWeek(preview,["WeekA40"]))&&
            NoEnrollment()&&s.Preview().Stamp==preview.Stamp,
            "批次成员已写入后中断，整批回滚且原预检仍有效");
        var keys=db.EnrollWeek(preview,["WeekA40"]);
        var batch=db.WeekIntakeHistory().Single();
        Test(keys.Distinct().Count()==2&&batch.Pending==2&&batch.Items.All(i=>keys.Contains(i.Id))&&
            Count("arrival_watch")==2&&Count("shelf_receipt")==2&&Count("week_intake_member")==2,
            "解除故障后重用预检，两番各一次登记并归入同一批次");

        Test(Interrupted("""
            NEW.kind='INBOX_CANCEL' AND (SELECT count(DISTINCT show_id) FROM local_inbox WHERE state='已取消')=2
            """,()=>db.CancelWeekIntake(batch))&&db.WeekIntakeHistory().Single().Stamp==batch.Stamp,
            "第二番撤销中断，两条等待及原批次凭据均保留");
        Test(db.CancelWeekIntake(batch)==2&&db.WeekIntakeHistory().Single().Items.All(i=>i.Status=="已取消"),
            "原批次重试完整撤销，两条历史均可查");

        var next=db.EnrollWeek(s.Preview(),[]);
        var stale=db.WeekIntakeHistory().Single(b=>b.Id!=batch.Id);
        using(var peer=new Store(s.Database)){
            Test(!next.Intersect(keys).Any()&&peer.CancelInbox(stale.Items.Single(i=>i.Show=="WeekA40").Id),
                "重新登记取得新编号，另一连接可单独撤销第一番");
        }
        var events=db.Events().ToArray();
        bool denied=false;
        try{db.CancelWeekIntake(stale);}
        catch(InvalidOperationException){denied=true;}
        var fresh=db.WeekIntakeHistory().Single(b=>b.Id==stale.Id);
        Test(denied&&events.SequenceEqual(db.Events())&&fresh.Pending==1&&fresh.Items.Single(i=>i.Waiting).Show=="WeekB40",
            "单项操作使批次确认过期，不沿用旧确认撤销第二番");
        Test(db.CancelWeekIntake(fresh)==1&&db.Inbox().Count==4&&db.Inbox().All(i=>i.Status=="已取消")&&
            db.WeekIntakeHistory().Length==2&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "刷新只撤剩余一番，保留两批四条记录且无出片投稿");
    }
}
