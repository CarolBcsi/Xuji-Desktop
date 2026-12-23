using System.Text.Json.Nodes;
using Xuji.Core;

public static class HealthFlowTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"观察日报 · "+label);
        static bool Refused(Action action){
            try{action();return false;}
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        using var w=new WeekSandbox(temp,fixture);
        const string show="WeekA40",other="WeekB40";
        var db=w.Db;
        db.ApplyWeek(w.Preview());
        var otherRoutes=db.SourceRoutes(other,1);
        var file=w.FileFor("400001-fsdm-detail.json");
        var initial=File.ReadAllText(file);
        var update=File.ReadAllText(w.FileFor("400001-fsdm-update.json"));
        var hit=db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
        var slot=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        long Arm(Store store){
            var digest=Store.PackDigest(store.PreviewPack(hit,file,"主线",0));
            return store.ArmShelf(hit,file,"主线",0,0,19,35,store.Control().Generation,digest);
        }
        int[] Active(Store store)=>store.SourceOptions(show,1).Where(x=>x.Source==hit.Source)
            .Select(x=>x.Episode).Order().ToArray();
        Test(db.ReadHealth().Rows.Length==0,"仅映射两部番，不虚构已完成的观察");
        db.StartDrill();
        long generation=db.Control().Generation,id=Arm(db);
        bool Poll(DateTimeOffset time)=>db.PollShelf(time,generation);
        var armed=db.ReadHealth().Rows.Single();
        Test(armed.Id==id&&armed is {Result:"未检查",Current:"未知",Checked:null,State:"等待",CanRepair:false}
            &&armed.Episodes.SequenceEqual([2,3])&&!Poll(slot.AddSeconds(-1)),
            "登记保留基线，不把未到期当成没有更新");
        Test(Poll(slot.ToUniversalTime())&&!Poll(slot)&&db.ReadHealth().Rows.Single() is
            {Result:"无新增",Current:"2",Added.Length:0} same&&same.Checked==slot&&same.Trusted==slot,
            "按上海时槽首次观察无新增，同一时槽不重复领取");
        File.WriteAllText(file,update);
        var second=slot.AddDays(1);
        Test(Poll(second)&&db.ReadHealth().Rows.Single() is {Result:"正常更新",Current:"3",Delta:"6"} fresh
            &&fresh.Checked==second&&fresh.Trusted==second&&fresh.Added.SequenceEqual([6])
            &&fresh.Episodes.SequenceEqual([2,3,6])&&Active(db).SequenceEqual([2,3,6]),
            "次日只新增第六集，当前数量不按最高集号计算");
        File.WriteAllText(file,"{");
        var third=slot.AddDays(2);
        Test(Poll(third)&&db.ReadHealth().Rows.Single() is
            {State:"待复核",Result:"待复核",Current:"未知",Previous:"3",Next:null,Added.Length:0,CanRepair:false} failed
            &&failed.Checked==third&&failed.Trusted==second&&failed.Episodes.SequenceEqual([2,3,6])
            &&Refused(()=>db.PreviewRepair(failed)),
            "坏页保留前一日可信时间与集号，当前未知，运行时不允许修复");
        Test(Active(db).Length==0&&db.SourceRoutes(show,1).Select(x=>x.Episode).SequenceEqual([1,2,4,5])
            &&otherRoutes.SequenceEqual(db.SourceRoutes(other,1))&&!Poll(third.AddDays(1)),
            "撤出坏线路独占的三、六集，重合集沿用其他来源，另一部番不受影响");
        db.Stop();
        db.Dispose();
        using var restart=new Store(w.Database);
        var row=restart.ReadHealth().Rows.Single();
        Test(row.Id==id&&row.CanRepair&&row.Trusted==second&&row.Checked==third&&row.Episodes.SequenceEqual([2,3,6])
            &&restart.Control().Intent=="stopped"&&Active(restart).Length==0,
            "重开停机库仍能核对失败与最近可信证据，历史不自动生成线路");
        File.WriteAllText(file,initial);
        Test(Refused(()=>restart.PreviewRepair(row))&&Active(restart).Length==0,
            "回退到首次快照缺少后续第六集，不能按旧基线修复");
        var extended=JsonNode.Parse(update)!;
        extended["lines"]![0]!["episodes"]!.AsArray().Add(7);
        File.WriteAllText(file,extended.ToJsonString());
        var repair=restart.PreviewRepair(row);
        Test(repair.Episodes.SequenceEqual([2,3,6,7])&&repair.Added.SequenceEqual([7])&&Active(restart).Length==0,
            "完整详情预检对比最近可信记录，只报告新增第七集且不提前写入");
        Test(restart.ApplyRepair(repair)==1&&Active(restart).SequenceEqual([2,3,6,7])
            &&restart.ReadHealth().Rows.Single() is {Result:"已修复",Current:"4",Delta:"7",CanRepair:false,Next:null}
            &&Refused(()=>restart.ApplyRepair(repair))&&otherRoutes.SequenceEqual(restart.SourceRoutes(other,1)),
            "仅恢复原线路与正确增量，修复确认不可重放");
        restart.StartDrill();
        long next=restart.Control().Generation;
        var fourth=slot.AddDays(3);
        Test(next!=generation&&!restart.PollShelf(fourth,generation)&&!restart.PollShelf(fourth,next),
            "重新启动不沿用原计划，旧代次与当前代次都不领取");
        var replacement=Arm(restart);
        Test(replacement!=id&&restart.PollShelf(fourth,next)&&!restart.PollShelf(fourth,next)
            &&restart.ReadHealth().Rows.Single(x=>x.Id==id) is {Result:"已修复",Next:null}
            &&restart.ReadHealth().Rows.Single(x=>x.Id==replacement) is {Result:"无新增",Current:"4"} resumed
            &&resumed.Checked==fourth,"明确重排后仅新计划观察一次，旧修复记录不变");
        restart.Stop();
        Test(restart.Jobs().Count==0&&restart.Inbox().Count==0&&restart.Intakes().Count==0
            &&restart.RenderJobs().Count==0&&restart.Submissions().Count==0
            &&restart.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload),
            "全程仅追踪，未创建标签任务、收件、渲染或投稿");

        using var ahead=new WeekSandbox(temp,fixture);
        var daily=ahead.Db;
        daily.ApplyWeek(ahead.Preview());
        var source=daily.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
        var detail=ahead.FileFor("400001-fsdm-detail.json");
        File.Copy(ahead.FileFor("400001-fsdm-update.json"),detail,true);
        daily.StartDrill();
        var gen=daily.Control().Generation;
        var baseline=Store.PackDigest(daily.PreviewPack(source,detail,"主线",0));
        daily.ArmShelf(source,detail,"主线",0,0,19,35,gen,baseline);
        Test(Active(daily).SequenceEqual([2,3])&&daily.ReadHealth().Rows.Single().Episodes.SequenceEqual([2,3,6]),
            "登记详情比原映射多第六集，登记保留最新基线但不提前改映射");
        Test(daily.PollShelf(slot,gen)&&daily.ReadHealth().Rows.Single() is {Result:"无新增",Current:"3",Added.Length:0}
            &&daily.ShelfSchedules().Single().Note=="本机观察 3 集，新增 0 集。"&&Active(daily).SequenceEqual([2,3,6]),
            "首检同步映射，日报与计划说明均不把登记前已见第六集重复计为新增");
        File.WriteAllText(detail,extended.ToJsonString());
        Test(daily.PollShelf(second,gen)&&daily.ReadHealth().Rows.Single() is {Result:"正常更新",Current:"4"} later
            &&later.Added.SequenceEqual([7])&&daily.ShelfSchedules().Single().Note=="本机观察 4 集，新增 1 集。"
            &&Active(daily).SequenceEqual([2,3,6,7]),"首检后的次日仅新增第七集，日报、计划与映射一致");
        daily.Stop();
    }
}
