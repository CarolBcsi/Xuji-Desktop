using Xuji.Core;
public static class WeekRouteTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"整周联搜 · "+label);
        const string a="WeekA40",b="WeekB40";
        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        var factory=w.Preview();
        string af=RouteSandbox.PreferRice(db);
        Test(factory.CanApply&&factory.Items[0].Sweep!.Routes.Select(x=>x.Source)
                .SequenceEqual([af,"FSDM","FSDM",af,"AniCh"]),
            "默认顺序下番薯赢得第二集，稀饭补齐第一、四集，AniCh 补齐第五集");
        var first=w.Preview();
        if(!first.CanApply)throw new InvalidDataException(string.Join("; ",first.Items.Select(x=>x.Title+":"+x.Status+" "+string.Join("/",x.Sweep?.Rows.Select(r=>r.Note)??[]))));
        Test(!first.CanArm&&first.Items.Length==2&&first.Items.Sum(x=>x.Updates)==6&&
            first.Items.Select(x=>x.Episodes).SequenceEqual([5,4])&&db.SourceRoutes(a,1).Length==0&&db.SourceRoutes(b,1).Length==0,
            "日历双番一次预检，六条来源映射与九个番集，不改追踪表");
        Test(first.Items[0].Sweep!.Routes.Select(x=>x.Source).SequenceEqual([af,af,"FSDM",af,"AniCh"])&&
            first.Items[1].Sweep!.Routes.Select(x=>x.Source).SequenceEqual([af,"FSDM",af,"AniCh"]),
            "用户指定稀饭优先后按每集独立选择简中、原站与备选，不采用清单书写顺序");
        Test(db.ApplyWeek(first)==6&&db.SourceRoutes(a,1).Length==5&&db.SourceRoutes(b,1).Length==4&&
            db.SweepHistory(a,1).Single().Sources==3&&db.SweepHistory(b,1).Single().Sources==3,
            "停止时一并写入两季清单与六条线路，可按番追溯");
        var again=w.Preview();
        Test(!again.CanArm&&!again.CanApply&&again.Items.All(x=>x.Updates==0)&&
            db.ReadDesk(a,1).Rows.All(x=>!x.CanReceive)&&db.ReadDesk(b,1).Rows.All(x=>!x.CanReceive),
            "相同快照不重写，两个按季工作台只观察无独立缺集不收件");
        db.StartDrill();
        var active=w.Preview();
        Test(active.CanArm&&!active.CanApply&&active.Items.All(x=>x.Schedules==3),
            "离线运行另行预检，写入权限与排期权限互斥");
        var ids=db.ArmWeek(active,19,35);
        var plans=db.ShelfSchedules();
        Test(ids.Length==6&&ids.Distinct().Count()==6&&plans.All(p=>p.State=="等待"&&p.Hour==19&&p.Minute==35&&
            p.Weekday==(p.Hit.Show==a?3:7))&&!w.Preview().CanArm,"各按上海周三和周日排期，不重复登记");
        File.Copy(w.FileFor("400001-fsdm-update.json"),w.FileFor("400001-fsdm-detail.json"),true);
        File.Copy(w.FileFor("400002-fsdm-update.json"),w.FileFor("400002-fsdm-detail.json"),true);
        var generation=db.Control().Generation;
        var wed=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        int Poll(DateTimeOffset now){
            int n=0;
            while(n<8&&db.PollShelf(now,generation))n++;
            return n;
        }
        Test(Poll(wed.AddSeconds(-1))==0&&Poll(wed.ToUniversalTime())==3&&Poll(wed)==0&&
            db.SourceRoutes(a,1).Single(r=>r.Episode==6).Source=="FSDM"&&db.SourceRoutes(b,1).Length==4,
            "周三到点仅星港观察三源，主线新增第六集，重复轮询不重入");
        var sunday=wed.AddDays(4);
        Test(Poll(sunday)==3&&db.SourceRoutes(b,1).Single(r=>r.Episode==5).Source=="FSDM"&&
            db.ShelfSchedules().Count(p=>p.Last==sunday)==3&&db.ShelfSchedules().Count(p=>p.Last==wed)==3,
            "周日只更新云帆第五集，保留周三分站时钟");
        using var reopened=new Store(w.Database);
        var sheet=reopened.ReadWeek(1);
        var chosen=sheet.Filter(3,"","已排期");
        Test(chosen.Single().Waiting==3&&reopened.CancelWeek(sheet,chosen)==3&&
            reopened.ShelfSchedules().Count(x=>x.State=="已撤销")==3&&reopened.SourceRoutes(a,1).Length==6&&
            reopened.ReadWeek(1).Filter(0,"","已排期").Single().Show==b,
            "重开后只撤销周三三条观察，其他番与既有映射保留");
        db.Stop();
        Test(db.ShelfSchedules().Count(p=>p.State=="已失效")==3&&w.Board().Rows.All(r=>r.Waiting==0)&&
            db.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload)&&db.Intakes().Count==0&&db.Inbox().Count==0&&
            db.RenderJobs().Count==0&&db.Submissions().Count==0&&db.Jobs().Count==0,
            "停机后剩余排期失效，未开启下载上传或创建业务任务");
    }
}
