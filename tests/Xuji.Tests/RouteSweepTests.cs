using Xuji.Core;

public static class RouteSweepTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"选源联搜 · "+label);
        static bool Refused(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        const string a="WeekA40",b="WeekB40",site="FSDM";
        using var week=new WeekSandbox(temp,fixture);
        var db=week.Db;
        RouteSandbox.PreferRice(db);
        var providers=db.SourceProviders();
        var flow=providers.Single(x=>x.Name=="xfdmnext").Id;
        string[] local=[site,..providers.Where(x=>x.Id!=site).Select(x=>x.Id)];
        void Save(string show,string[] order,string pin="")=>
            db.ApplyRouteOrder(db.PreviewRouteOrder(db.ReadRouteReview(show,1),order,pin));
        SweepPreview One()=>db.PreviewSweep(a,1,week.FileFor("400001.json"));
        static SweepPreview For(WeekPreview preview,string id)=>preview.Items.Single(i=>i.Row.Show==id).Sweep!;
        var initial=week.Preview();
        var before=One();
        Test(initial.CanApply&&before.CanApply&&before.Routes[1].Source==flow&&
            For(initial,a).Routes.SequenceEqual(before.Routes),"首次联搜前两种预检均选简中，不依赖清单书写顺序");
        Save(a,local);
        var single=One();
        var batch=week.Preview();
        Test(single.Rows.Select(x=>x.Source).SequenceEqual([site,flow,"AniCh"])&&
            single.Routes.Select(x=>x.Source).SequenceEqual([flow,site,site,flow,"AniCh"])&&
            single.Routes[1].Alternatives==1&&For(batch,a).Routes.SequenceEqual(single.Routes)&&
            For(batch,b).Routes[0].Source==flow,"未导入分集也能先定本季顺序，整周双番分别采用本季和全局顺序");
        Save(a,[]);
        Test(One().Routes.SequenceEqual(before.Routes)&&Refused(()=>db.ApplySweep(before))&&
            Refused(()=>db.ApplyWeek(initial))&&db.SourceRoutes(a,1).Length==0&&db.SourceRoutes(b,1).Length==0,
            "顺序改后改回，拒绝旧单番和旧整周确认，未写任何映射");
        Save(a,local);
        var fresh=week.Preview();
        Test(db.ApplyWeek(fresh)==6&&db.SourceRoutes(a,1).Select(x=>x.Source).SequenceEqual(single.Routes.Select(x=>x.Source))&&
            db.SourceRoutes(b,1)[0].Source==flow&&db.ReadRouteReview(a,1).Rows[1].Source==site,
            "整周六路落库后按季核对与联搜预览一致，另一番仍优选简中");
        File.Copy(week.FileFor("400001-fsdm-update.json"),week.FileFor("400001-fsdm-detail.json"),true);
        File.Copy(week.FileFor("400002-fsdm-update.json"),week.FileFor("400002-fsdm-detail.json"),true);
        var pending=week.Preview();
        Test(pending.CanApply&&pending.Items.Sum(i=>i.Updates)==2,"两番新增分集均由原站提供，更新预检各写一路");
        Save(b,[],"AniCh");
        using(var other=new Store(week.Database)){
            var held=other.ReadRouteReview(b,1);
            Test(held.Rows.Length==4&&held.Filter("无来源").Select(x=>x.Episode).SequenceEqual([1,2,3])&&
                held.Rows.All(x=>!x.CanReceive&&!x.CanMirror)&&other.SourceRoutes(b,1).Single().Episode==4,
                "没有独立目录时重开仍显示固定后失去来源的三集，但不能收件或镜像");
        }
        var mixed=week.Preview();
        var pinned=For(mixed,b);
        Test(Refused(()=>db.ApplyWeek(pending))&&db.SourceRoutes(a,1).Length==5&&
            mixed.CanApply&&pinned.Rows.Count(r=>r.Status=="非固定源")==2&&
            pinned.Routes.Single() is {Source:"AniCh",Episode:4}&&!pinned.CanApply,
            "另一番固定备选即作废整批旧预览，缺集也不从非固定源读取");
        Test(db.ApplyWeek(mixed)==1&&db.SourceRoutes(a,1).Last() is {Episode:6,Source:site}&&
            db.SourceRoutes(b,1).Single().Source=="AniCh","混合策略整周增量只写允许的原站更新，不覆写另一番映射");
        Save(b,[]);
        var update=db.PreviewSweep(b,1,week.FileFor("400002.json"));
        Test(update.CanApply&&update.Routes.Length==5&&update.Routes[0].Source==flow&&
            db.ApplySweep(update)==1&&db.SourceRoutes(b,1).Last() is {Episode:5,Source:site}&&
            !week.Preview().CanApply,"解除固定后单番补入此前跳过的第五集，全周复查不重复写入");
        Save(a,[]);
        Test(db.SourceRoutes(a,1)[1].Source==flow&&db.SourceRoutes(a,1).Length==6&&
            db.SweepHistory(a,1).Length==2&&db.SweepHistory(b,1).Length==2&&
            db.Intakes().Count==0&&db.Inbox().Count==0&&db.Submissions().Count==0,
            "恢复全局重选重叠集但保留新增集与两番历史，不创建收件及投稿");
    }
}
