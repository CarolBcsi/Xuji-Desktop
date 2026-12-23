using Xuji.Core;

public static class EditionWeekTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"版本周表 · "+name);
        const string a="WeekA40",b="WeekB40";
        using var week=new WeekSandbox(root,examples);
        var db=week.Db;
        // Change only the sandbox copies. Keep the line identity consistent in both snapshots.
        foreach(string name in new[]{"400001.json","400001-xfdmnext-detail.json"}){
            string path=week.FileFor(name);
            File.WriteAllText(path,File.ReadAllText(path).Replace("简中","普通线路",StringComparison.Ordinal));
        }
        void Choose(string mode)=>db.SaveEdition(db.PreviewEdition(db.ReadEdition(a,1),mode,false));
        static WeekItem Find(WeekPreview sheet,string id)=>sheet.Items.Single(x=>x.Row.Show==id);
        var old=week.Preview();
        var other=Find(old,b).Sweep!.Routes;
        Test(old.CanApply&&Find(old,a).Episodes==5&&other.Length==4,"两番六源可观察，未标明字幕的星港五集按默认顺序计入");
        Choose("仅简中");
        bool stale=false;
        try{db.ApplyWeek(old);}catch(InvalidOperationException){stale=true;}
        Test(stale&&db.SourceOptions(a,1).Length==0&&db.SourceOptions(b,1).Length==0,
            "仅一番更换字幕偏好也须重新核准整周，旧确认不先行写入云帆");
        var strict=week.Preview();
        var hidden=Find(strict,a);
        Test(strict.CanApply&&hidden.Episodes==0&&hidden.Updates==3&&hidden.Status.Contains("仅观察")&&
            hidden.Sweep!.Rows.Sum(r=>r.Episodes.Length)==6&&Find(strict,b).Sweep!.Routes.SequenceEqual(other),
            "严格模式全排除仍可写入观察映射，预览不将零条可选路线当作联搜失败");
        Test(db.ApplyWeek(strict)==6&&db.SourceRoutes(a,1).Length==0&&db.SourceRoutes(b,1).Length==4&&
            db.ReadEdition(a,1).Rows is {Length:6} rows&&rows.All(r=>r.Language=="未知"&&!r.Eligible&&!r.Winner),
            "提交后逐行保留被排除的六条映射，未向星港分配任何路线");
        var unaffected=db.SourceRoutes(b,1);
        db.StartDrill();
        var active=week.Preview();
        Test(active.CanArm&&!active.CanApply&&Find(active,a) is {Schedules:3,Episodes:0}&&Find(active,b).Schedules==3,
            "没有可接收版本时仍能按更新日观察三个来源，未阻止另一番排期");
        var ids=db.ArmWeek(active,19,35);
        var again=week.Preview();
        Test(ids.Distinct().Count()==6&&!again.CanArm&&Find(again,a).Status.Contains("仅观察")&&
            db.ShelfSchedules().Count(p=>p.Hit.Show==a&&p.Weekday==3&&p.State=="等待")==3,
            "两部番各登记三条独立计划，重读时不重复排期");
        File.Copy(week.FileFor("400001-fsdm-update.json"),week.FileFor("400001-fsdm-detail.json"),true);
        var slot=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        var generation=db.Control().Generation;
        int ticks=0;
        while(ticks<7&&db.PollShelf(slot,generation))ticks++;
        Test(ticks==3&&db.ReadEdition(a,1).Rows.Single(r=>r.Episode==6) is {Source:"FSDM",Eligible:false}&&
            db.SourceRoutes(a,1).Length==0&&db.SourceRoutes(b,1).SequenceEqual(unaffected),
            "周三自动观察新到第六集仍排除未知字幕，云帆映射及版本凭据不变");
        db.Stop();
        Choose("不限");
        var restored=db.SourceRoutes(a,1);
        Test(restored.Select(r=>r.Episode).SequenceEqual([1,2,3,4,5,6])&&restored.Last().Source=="FSDM"&&
            restored.Take(5).Select(r=>r.Source).SequenceEqual(Find(old,a).Sweep!.Routes.Select(r=>r.Source)),
            "放宽后无需再次搜索，首批五集与自动观察新增集均按原顺序恢复");
        Test(db.Control().Intent=="stopped"&&db.ShelfSchedules().All(p=>p.State=="已失效")&&db.Inbox().Count==0&&
            db.Intakes().Count==0&&db.Submissions().Count==0&&db.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload),
            "放宽不重启旧观察、不授予下载投稿权限、不创建收件或模拟受理");
    }
}
