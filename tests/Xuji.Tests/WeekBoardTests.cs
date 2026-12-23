using Xuji.Core;

public static class WeekBoardTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"整周名单 · "+name);
        static bool Refuses<T>(Action action) where T:Exception{
            try{action();return false;}catch(T){return true;}
        }
        var file=Path.Combine(temp,"week-board-"+Guid.NewGuid().ToString("N")+".db");
        using var db=new Store(file);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        var initial=db.Events();
        Test(db.ReadWeek(1).Rows.Length==0&&db.Events().SequenceEqual(initial)&&
            Refuses<ArgumentOutOfRangeException>(()=>db.ReadWeek(0))&&
            Refuses<OperationCanceledException>(()=>db.ReadWeek(1,new CancellationToken(true))),
            "空库读取不写事件，非法季号与已取消读取不返回快照");
        db.UpsertLibraryShow("Sky40","天空","长空",["雲海"],"1002");
        db.UpsertLibraryShow("Sail40","远航 (2026)","远航",[],"1001");
        db.UpsertLibraryShow("Town40","小城","小城",[],"");
        db.UpsertLibraryShow("Missing40","北坡","北坡",[],"");
        db.UpsertLibraryShow("Past40","夕照","夕照",[],"");
        db.UpsertLibraryShow("Also40","落日","落日",["夕照"],"");
        db.SetPermission("Sky40","tracking",true);
        db.SetFullCompletion("Sky40",true);
        db.SaveBangumiCalendar([
            new(1001,"Clouds","云海",3,2026),new(1002,"Sail","遠航",7,2026),
            new(1003,"Sail","远航",2,2025),new(1004,"Clouds S2","云海 第二季",1,2026),
            new(1005,"City","小城",3,2025),new(1006,"City","小城",4,2026),
            new(1007,"Sunset","夕照",6,2026),new(1008,"Unlisted","",0,0)
        ]);
        db.BindBangumi("Past40",1007);
        db.RemoveLibraryShow("Past40");
        var before=db.Events();
        var first=db.ReadWeek(1);
        var sky=first.Filter(3,"ＳＫＹ４０","可关联").Single();
        Test(first.Filter(3,"天空","全部").Single()==sky&&first.Filter(3,"Clouds","全部").Single()==sky&&
            first.Filter(3,"雲海","全部").Single()==sky,"本地改名仍能按站名、原名和简繁别名定位");
        var sail=first.Filter(7,"1002","可关联").Single();
        Test(first.Filter(0,"","可关联").SequenceEqual([sky,sail])&&
            sky is {Show:"Sky40",Subject:1001,Day:"周三",Tracking:true}&&
            sail is {Show:"Sail40",Subject:1002,Day:"周日",Tracking:false}&&
            first.Filter(0,"遠航","可关联").Single()==sail&&first.Filter(3,"远航","全部").Length==0,
            "按星期、简繁标题、条目和番库编号筛选，不误用互换的合集编号");
        Test(first.Filter(8,"","全部").Length==2&&
            first.Filter(8,"Unlisted","待核对").Single() is {Show:"",Subject:1008,Status:"仅日历"}&&
            first.Filter(8,"北坡","待核对").Single() is {Subject:0,Status:"待匹配"}&&
            first.Rows.Single(r=>r.Subject==1003).Show=="",
            "待定星期保留仅日历与仅番库行，错年不抢占同名作品");
        var ambiguous=first.Filter(3,"小城","待核对").Single();
        Test(ambiguous is {Subject:1005,CanBind:false}&&first.Filter(4,"小城","可关联").Length==0&&
            first.Rows.Count(r=>r.Show=="Town40"&&!r.CanBind)==2,
            "跨日同名即使筛成单行也不能批量关联");
        var owned=first.Rows.Single(r=>r.Subject==1007);
        Test(!first.Rows.Any(r=>r.Show=="Past40")&&owned is {Show:"Also40",Bound:false,CanBind:false}&&
            db.BangumiFor("Past40")==1007,"已移出番不在周表，保留原归属且阻止别名抢占");
        bool Denied(WeekSheet sheet,params WeekRow[] selected)=>
            Refuses<InvalidOperationException>(()=>db.BindWeek(sheet,selected));
        Test(Denied(first)&&Denied(first,sky,sky)&&Denied(first,sky,owned)&&Denied(first,sky,ambiguous)&&
            Denied(first,sky,sail with{Subject=1003})&&Denied(first with{Rows=[sky]},sky)&&
            Refuses<OperationCanceledException>(()=>db.BindWeek(first,[sky,sail],new CancellationToken(true)))&&
            db.BangumiFor(sky.Show)==null&&db.BangumiFor(sail.Show)==null&&db.Events().SequenceEqual(before),
            "混选、空选、重复、伪造行表与取消均无部分关联或事件");
        using(var other=new Store(file)){
            other.SetPermission(sky.Show,"tracking",false);
            other.SetPermission(sky.Show,"tracking",true);
        }
        var second=db.ReadWeek(1);
        Test(first.Rows.SequenceEqual(second.Rows)&&first.Stamp!=second.Stamp&&Denied(first,sky,sail),
            "另一个连接关开追踪，即使界面内容恢复仍不接受旧选择");
        db.SaveBangumiCalendar([new(1001,"Clouds","云海",5,2026)]);
        var moved=db.ReadWeek(1);
        Test(Denied(second,sky,sail)&&moved.Filter(5,"","可关联").Single().Subject==1001,
            "更新日移动后旧批次失效，新周表显示最新星期");
        var picks=moved.Filter(0,"","可关联");
        Test(db.StartOffline(moved.Generation,false)&&Denied(moved,picks)&&
            !db.ReadWeek(1).Rows.Any(r=>r.CanBind),"离线运行时不允许确认关联");
        db.Stop();
        var current=db.ReadWeek(1);
        var permissions=db.Shows();
        var control=db.Control();
        Test(Denied(moved,picks)&&db.BindWeek(current,picks.Reverse().ToArray())==2&&
            db.BangumiFor(sky.Show)==1001&&db.BangumiFor(sail.Show)==1002&&
            db.Events().Count(e=>e.Kind=="BANGUMI_BOUND")==3&&Denied(current,picks),
            "停止不恢复旧选择，重选逆序批次按身份关联且不能重放");
        using var reopened=new Store(file);
        var linked=reopened.ReadWeek(1);
        Test(linked.Filter(0,"","已关联").Length==2&&linked.Filter(0,"","可联搜") is [{Show:"Sky40"}]&&
            linked.Rows.Single(r=>r.Show=="Sail40") is {CanSearch:false,Bound:true}&&
            linked.Filter(0,"","已排期").Length==0,
            "重开后仅追踪已开者可联搜，关联不等于开启下载或观察计划");
        var sequel=reopened.ReadWeek(2);
        Test(sequel.Rows.Single(r=>r.Show==sky.Show) is {Subject:1001,Bound:true,CanSearch:false,Status:"关联待核"}&&
            sequel.Rows.Single(r=>r.Subject==1004).Show==""&&reopened.BangumiFor(sky.Show)==1001,
            "换季后保留原条目并标待核，不自动转绑续作");
        Test(reopened.Shows().SequenceEqual(permissions)&&reopened.Control()==control&&reopened.FullCompletion(sky.Show)&&
            reopened.Jobs().Count==0&&reopened.ShelfSchedules().Length==0&&reopened.Intakes().Count==0&&
            reopened.Inbox().Count==0&&reopened.RenderJobs().Count==0&&reopened.Submissions().Count==0&&
            reopened.MirrorJobs().Length==0,"批量关联不改变三开、整部补全或停机代次，不产生业务任务");
    }
}
