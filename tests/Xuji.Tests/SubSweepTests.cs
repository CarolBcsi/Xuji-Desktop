using Xuji.Core;

public static class SubSweepTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"分集联搜 · "+label);
        static bool Refused(Action apply){
            try{apply();return false;}catch(InvalidOperationException){return true;}
        }
        const string show="WeekA40",other="WeekB40";
        using var week=new WeekSandbox(temp,fixture);
        var db=week.Db;
        SubscriptionSheet Read()=>db.ReadSubscription(show,1);
        void Set(string mode,string range)=>db.ApplySubscription(db.PreviewSubscription(Read(),mode,range));
        SweepPreview Single()=>db.PreviewSweep(show,1,week.FileFor("400001.json"));
        string? Journal(int n)=>db.DeskJournal(show,1,n).SingleOrDefault(r=>r.Stage=="分集订阅")?.State;

        var one=Single();
        var two=week.Preview();
        Set("只追","6+");
        Test(one.CanApply&&two.CanApply&&Read().Rows.Length==0&&db.Subscription(show,1).Includes(6)&&
            !db.Subscription(show,1).Includes(5),"尚无映射就能设置未来范围，不凭空增加分集");
        Test(Refused(()=>db.ApplySweep(one))&&Refused(()=>db.ApplyWeek(two))&&db.SourceRoutes(show,1).Length==0,
            "更改订阅使此前单番和整周联搜确认同时失效");
        Set("全季","");
        Test(Single().Routes.SequenceEqual(one.Routes)&&Refused(()=>db.ApplySweep(one))&&Refused(()=>db.ApplyWeek(two))&&
            db.SourceRoutes(other,1).Length==0,"改回全季也不能重用最初的确认，另一番不被部分写入");

        Set("只追","6+");
        var fresh=week.Preview();
        Test(db.ApplyWeek(fresh)==6&&db.SourceRoutes(show,1).Length==5&&db.SourceOptions(show,1).Length==6&&
            db.SourceOptions(other,1).Length==5&&Read().Rows.All(x=>!x.Included)&&
            db.ReadSubscription(other,1).Rows.All(x=>x.Included),"只追未来集仍保留两番六路十一条映射，另一番不继承限制");
        Test(Journal(2)=="仅观察"&&db.DeskJournal(show,1,2).Count(x=>x.Stage=="当前来源")==2&&
            !db.DeskJournal(other,1,1).Any(x=>x.Stage=="分集订阅"),"未订阅的重叠集仍能核对首选和候补，全季不增加限制提示");
        File.Copy(week.FileFor("400001-fsdm-update.json"),week.FileFor("400001-fsdm-detail.json"),true);
        var update=Single();
        Test(update.CanApply&&db.ApplySweep(update)==1&&Read().Rows.Single(x=>x.Included).Episode==6&&
            Journal(6)=="已订阅"&&Journal(5)=="仅观察"&&!week.Preview().CanApply,
            "原站增量只写一次，第六集自动进入开放区间，既有五集仍只观察");

        db.SetPermission(show,"download",true);
        if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("离线队列启动失败");
        try{
            var sheet=week.Board();
            Test(db.ReadDesk(show,1).Rows.Single(x=>x.Episode==6) is {Subscribed:true,CanReceive:false,CanMirror:false}&&
                db.ReadWeekReceiving(sheet,sheet.Rows).Filter("可投递","").Length==0&&
                db.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0,"已订阅且允许下载仍需独立缺集，整周和工作台均不允许投递");
        }finally{db.Stop();}
        Set("全季","");
        Test(Read().Rows.Length==6&&Read().Rows.All(r=>r.Included)&&Journal(6)==null&&db.Inbox().Count==0&&
            db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "恢复全季保留新增映射并移除逐集限制提示，全程未自动创建业务任务");
    }
}
