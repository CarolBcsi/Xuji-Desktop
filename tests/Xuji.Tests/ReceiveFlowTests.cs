using Xuji.Core;
public static class ReceiveFlowTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"周收件 · "+label);
        static bool Reject(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        using(var unmapped=new WeekSandbox(temp,fixture)){
            var sheet=unmapped.Board();
            var report=unmapped.Db.ReadWeekReceiving(sheet,sheet.Rows);
            Test(report.Rows.All(x=>!x.Eligible)&&!unmapped.Db.WeekIntakeHistory().Any(),"只有周表和关联不能替代来源或独立缺集证据");
        }
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var before=db.Events().ToArray();
        var board=s.Board();
        var chosen=board.Filter("可投递","");
        Test(board.Selected.Length==2&&board.Rows.Length==9&&chosen.Length==2&&chosen.All(x=>x.Season==1&&x.Episode==3)
            &&board.Rows.All(x=>!x.CanBind||x.Eligible),"逐季合并两番九行，过滤已持有集和未证实集");
        var subset=db.ReadWeekReceiving(board.Sheet,[board.Selected.First()]);
        Test(subset.Rows.All(x=>x.Show==board.Selected[0].Show)&&subset.Rows.Count(x=>x.Eligible)==1&&
            subset.Stamp!=board.Stamp,"只核对所选番剧，收件范围独立");
        var p=db.PreviewWeekEnrollment(board,chosen.Reverse().ToArray(),s.Folder,s.Tail);
        Test(p.Items.Select(i=>i.Row).SequenceEqual(chosen)&&p.Items.All(i=>!i.Present)&&p.TailHash==MediaEngine.Hash(s.Tail)&&
            before.SequenceEqual(db.Events())&&db.Inbox().Count==0,"逆序选择按周表排序，预检不落等待或事件");
        var ids=db.EnrollWeek(p,[]);
        var original=db.WeekIntakeHistory().Single();
        Test(ids.SequenceEqual(original.Items.Select(i=>i.Id))&&original is {Pending:2,Bound:0,Handed:0}&&
            db.Inbox().All(i=>!i.Bind&&i.TailHash==p.TailHash)&&s.Board().Rows.All(i=>!i.Eligible),
            "未授权时两番只准备，等待期间不重复推荐");
        Test(Reject(()=>db.EnrollWeek(p,[]))&&Reject(()=>db.CancelWeekIntake(original with{Items=original.Items[..1]}))&&
            db.WeekIntakeHistory().Single().Pending==2,"旧预检与不完整批次不能重放或撤回");
        Test(db.CancelWeekIntake(original)==2&&db.Inbox().All(x=>x.Status=="已取消")&&s.Board().Rows.Count(i=>i.Eligible)==2&&
            Reject(()=>db.EnrollWeek(p,[])),"撤销后可重新选择但旧授权不复活");
        var reopened=s.Board();
        var row=reopened.Filter("可投递","星港").Single();
        var key=db.EnrollWeek(db.PreviewWeekEnrollment(reopened,[row],s.Folder,s.Tail),[row.Show]).Single();
        var history=db.WeekIntakeHistory();
        Test(history.Length==2&&history[0].Id>history[1].Id&&history[0].Items.Single().Id==key&&history[0].Bound==1&&
            history[1].Id==original.Id&&history[1].Pending==0&&s.Board().Filter("可投递","").Single().Show=="WeekB40",
            "重选单番新授权单独记账，历史完整且另一番仍可投递");
        db.Stop();
        Test(s.Board().Rows.All(x=>!x.Eligible&&!x.CanBind)&&db.WeekIntakeHistory().All(x=>x.Pending==0)&&
            Reject(()=>db.CancelWeekIntake(history[0]))&&db.Submissions().Count==0,"停机不复用在途授权，不触发模拟投稿");
    }
}
