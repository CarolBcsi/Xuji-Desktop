using Xuji.Core;

public static class EditionSweepTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"版本联搜 · "+name);
        static bool Refused(Action work){
            try{work();return false;}catch(InvalidOperationException){return true;}
        }
        const string show="WeekA40",other="WeekB40",site="FSDM";
        using var week=new WeekSandbox(root,examples);
        var db=week.Db;
        RouteSandbox.PreferRice(db);
        var library=db.Shows();
        var providers=db.SourceProviders();
        var flow=providers.Single(x=>x.Name=="xfdmnext").Id;
        // Place the unlabelled original site ahead of the explicitly tagged line.
        string[] order=[site,..providers.Where(x=>x.Id!=site).Select(x=>x.Id)];
        db.ApplyRouteOrder(db.PreviewRouteOrder(db.ReadRouteReview(show,1),order,""));
        void Set(string mode)=>db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),mode,false));
        SweepPreview One()=>db.PreviewSweep(show,1,week.FileFor("400001.json"));
        static SweepPreview For(WeekPreview board,string id)=>board.Items.Single(x=>x.Row.Show==id).Sweep!;
        var original=One();
        var both=week.Preview();
        Test(both.CanApply&&original.CanApply&&original.Routes[1].Source==site&&
            For(both,show).Routes.SequenceEqual(original.Routes),"初次导入前单番与整周均按本季原站优先");
        Set("简中优先");
        var preferred=One();
        Test(preferred.Routes.Select(x=>x.Source).SequenceEqual([flow,flow,site,flow,"AniCh"])&&
            preferred.Routes[1].Alternatives==1&&For(week.Preview(),show).Routes.SequenceEqual(preferred.Routes),
            "简中提优只改变重叠集，原站独有第三集和备选第五集仍可回落");
        Test(Refused(()=>db.ApplySweep(original))&&Refused(()=>db.ApplyWeek(both))&&
            db.SweepHistory(show,1).Length==0&&db.SweepHistory(other,1).Length==0,
            "版本偏好变化作废旧单番和旧整周预检，未部分提交其他番");
        Set("不限");
        Test(One().Routes.SequenceEqual(original.Routes)&&Refused(()=>db.ApplySweep(original))&&
            Refused(()=>db.ApplyWeek(both))&&db.SourceRoutes(show,1).Length==0,
            "即使改回原模式且预览线路完全相同，旧确认仍不能使用");

        Set("仅简中");
        var batch=week.Preview();
        var selected=For(batch,show);
        Test(batch.CanApply&&selected.Routes.Select(x=>x.Episode).SequenceEqual([1,2,4])&&
            selected.Routes.All(r=>r.Source==flow&&r.Alternatives==0)&&
            selected.Rows.Sum(r=>r.Episodes.Length)==6&&For(batch,other).Routes.SequenceEqual(For(both,other).Routes),
            "严格模式预览仅保留简中三集，不删除其余观察映射或收窄另一番");
        Test(db.ApplyWeek(batch)==6&&db.SourceRoutes(show,1).Select(r=>r.Episode).SequenceEqual([1,2,4])&&
            db.ReadEdition(show,1).Rows.Count(r=>!r.Eligible)==3&&db.SourceOptions(other,1).Length==5,
            "六路观察一并保存，已排除的线路仍能从版本窗口追查");
        var unchanged=db.SourceRoutes(other,1);
        File.Copy(week.FileFor("400001-fsdm-update.json"),week.FileFor("400001-fsdm-detail.json"),true);
        var update=One();
        Test(update.CanApply&&update.Rows.Single(r=>r.Source==site).Added==1&&
            update.Routes.All(r=>r.Episode!=6)&&db.ApplySweep(update)==1&&!week.Preview().CanApply,
            "原站新增第六集仅写一次，未知字幕仍不进入严格优先清单");
        var history=db.SweepHistory(show,1);
        var mapped=db.ReadEdition(show,1).Rows;
        Test(history.Length==2&&mapped.Single(r=>r.Episode==6) is {Source:site,Eligible:false,Winner:false}&&
            db.ReadDesk(show,1).Rows.Single(r=>r.Episode==6) is {Route:null,CanReceive:false,CanMirror:false},
            "排除的新增集可核对原站来源，工作台不授予收件或镜像权限");
        Set("简中优先");
        Test(db.SourceRoutes(show,1).Select(r=>r.Source).SequenceEqual([flow,flow,site,flow,"AniCh",site])&&
            db.SweepHistory(show,1).SequenceEqual(history)&&db.SourceRoutes(other,1).SequenceEqual(unchanged),
            "放宽后无需重新搜索即可选择新增集，原联搜历史和另一番线路均不变");
        Set("不限");
        Test(db.Shows().SequenceEqual(library)&&db.SeasonProviders(show,1).Select(x=>x.Id).SequenceEqual(order)&&
            db.SourceRoutes(show,1)[1].Source==site&&db.ShelfSchedules().Length==0&&
            db.Inbox().Count==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "恢复原站首选不修改追踪权限、覆盖来源顺序、创建计划或交给业务队列");
    }
}
