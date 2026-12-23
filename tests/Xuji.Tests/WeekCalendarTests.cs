using Xuji.Core;

public static class WeekCalendarTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"整周改期 · "+label);
        static bool Refused(Action operation){
            try{operation();return false;}catch(InvalidOperationException){return true;}
        }
        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        const string a="WeekA40",b="WeekB40";
        db.ApplyWeek(w.Preview());
        var original=db.SourceRoutes(a,1);
        var calendar=db.BangumiEntries();
        var wed=calendar.Single(x=>x.Id==400001);
        var sun=calendar.Single(x=>x.Id==400002);
        db.StartDrill();
        var control=db.Control();
        // One independently approved daily plan shares the subject but not its update day.
        var hit=db.SourceCandidates(a,1).Single(x=>x.Source=="FSDM"&&x.Bound);
        var detail=w.FileFor("400001-fsdm-detail.json");
        var digest=Store.PackDigest(db.PreviewPack(hit,detail,"主线",0));
        long daily=db.ArmShelf(hit,detail,"主线",0,0,23,59,control.Generation,digest);
        var prior=w.Preview();
        var weekly=db.ArmWeek(prior,19,35);
        var plans=db.ShelfSchedules();
        var affected=plans.Where(x=>x.Hit.Show==a&&x.Weekday==3).Select(x=>x.Id).ToArray();
        Test(weekly.Length==5&&affected.Length==2&&plans.Length==6&&plans.All(p=>p.State=="等待")&&
            plans.Count(p=>p.Hit.Show==b&&p.Weekday==7)==3,"同一番有每日与周三观察，另一番独立周日观察");
        var events=db.Events();
        var shift=wed with{Weekday=7};
        Test(Refused(()=>db.SaveBangumiCalendar([shift,sun with{Year=sun.Year+1}]))&&
            calendar.SequenceEqual(db.BangumiEntries())&&db.Events().SequenceEqual(events)&&
            db.ShelfSchedules().All(p=>p.State=="等待"),"后条年份冲突回滚前条改期，日历、事件及计划不残留变更");
        db.SaveBangumiCalendar([wed with{Weekday=0},sun]);
        Test(db.ShelfSchedules().All(p=>p.State=="等待")&&calendar.SequenceEqual(db.BangumiEntries())&&
            db.Events().SequenceEqual(events),"未指定星期及原样重导不取消既有排期");
        var before=w.Board();
        using(var other=new Store(w.Database))other.SaveBangumiCalendar([shift]);
        var moved=w.Board();
        bool Expired()=>db.ShelfSchedules().Where(p=>affected.Contains(p.Id))
            .Count(p=>p.State=="已失效"&&p.Last==null&&p.Next==null)==2;
        Test(Expired()&&moved.Rows.Single(r=>r.Show==a) is {Weekday:7,Waiting:1}&&
            moved.Rows.Single(r=>r.Show==b) is {Weekday:7,Waiting:3}&&
            db.ShelfSchedules().Any(p=>p.Id==daily&&p.State=="等待"&&p.Weekday==0),
            "另一个窗口改期后立即撤下原周计划，不影响同番每日或其他番同星期计划");
        var whileMoved=w.Preview();
        Test(whileMoved.CanArm&&whileMoved.Items.Sum(r=>r.Schedules)==2&&
            Refused(()=>db.CancelWeek(before,before.Rows))&&original.SequenceEqual(db.SourceRoutes(a,1)),
            "改期只待重排两路，旧周表不能撤销，原有集号及线路完整");
        db.SaveBangumiCalendar([wed]);
        var slot=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        bool Poll(DateTimeOffset at)=>db.PollShelf(at,control.Generation);
        Test(Expired()&&!Poll(slot)&&Refused(()=>db.ArmWeek(whileMoved,19,35))&&
            Refused(()=>db.ArmWeek(prior,19,35))&&db.ShelfSchedules().Length==6,
            "改回周三不恢复旧同意，旧时槽不执行，两个旧预览都被拒绝");
        var fresh=w.Preview();
        var replacement=db.ArmWeek(fresh,20,10);
        Test(replacement.Length==2&&!replacement.Intersect(weekly).Any()&&Expired()&&
            db.ShelfSchedules().Where(p=>replacement.Contains(p.Id)).All(p=>p.Hit.Show==a&&p.Weekday==3)&&
            !w.Preview().CanArm&&Refused(()=>db.ArmWeek(fresh,20,10)),"重新确认只补原两路，不能重复登记每日或另一番计划");
        var newSlot=slot.AddMinutes(35);
        Test(!Poll(newSlot.AddSeconds(-1))&&Poll(newSlot)&&Poll(newSlot)&&!Poll(newSlot)&&Expired()&&
            db.ShelfSchedules().Count(p=>replacement.Contains(p.Id)&&p.Last==newSlot)==2&&
            db.ShelfSchedules().Where(p=>!replacement.Contains(p.Id)).All(p=>p.Last==null),
            "新时槽仅两条新计划各观察一次，旧记录与未到点计划不动");
        db.Stop();
        Test(db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0&&
            db.Shows().All(s=>s.Tracking&&!s.Download&&!s.Upload)&&w.Board().Rows.All(r=>r.Waiting==0),
            "改期与重排不授权收件、渲染或投稿，停机后无等待");
    }
}
