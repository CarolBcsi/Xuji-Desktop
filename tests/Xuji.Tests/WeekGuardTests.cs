using Xuji.Core;

public static class WeekGuardTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"整周防护 · "+label);
        static bool Denied<T>(Action attempt) where T:Exception{
            try{attempt();return false;}catch(T){return true;}
        }
        const string a="WeekA40",b="WeekB40";
        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        bool Empty()=>db.SweepHistory(a,1).Length==0&&db.SweepHistory(b,1).Length==0&&
            db.SourceRoutes(a,1).Length==0&&db.SourceRoutes(b,1).Length==0;
        bool Blocked(WeekPreview p)=>Denied<InvalidOperationException>(()=>db.ApplyWeek(p));
        var board=w.Board();
        var initial=w.Preview();
        var invalid=board.Rows[1] with{Weekday=4};
        Test(initial.CanApply&&Denied<InvalidOperationException>(()=>db.PreviewWeek(board,[],w.Folder))&&
            Denied<InvalidOperationException>(()=>db.PreviewWeek(board,[board.Rows[0],board.Rows[0]],w.Folder))&&
            Denied<InvalidOperationException>(()=>db.PreviewWeek(board,[board.Rows[0],invalid],w.Folder))&&Empty(),
            "空选、重复和末番星期被替换均拒绝，不登记映射");
        var cancelled=new CancellationToken(true);
        Test(Denied<OperationCanceledException>(()=>db.PreviewWeek(board,board.Rows,w.Folder,cancelled))&&
            Denied<OperationCanceledException>(()=>db.ApplyWeek(initial,cancelled))&&Empty(),
            "取消预检或取消写入时两番均无残留");
        var search=w.FileFor("400002-fsdm-search.json");
        var detail=w.FileFor("400002-fsdm-detail.json");
        var manifest=w.FileFor("400002.json");
        // Keep JSON semantics, length and last write time; only the exact bytes change.
        var original=File.ReadAllBytes(detail);
        var modified=(byte[])original.Clone();
        int space=Array.IndexOf(modified,(byte)' ');
        modified[space]=(byte)'\t';
        var time=File.GetLastWriteTimeUtc(detail);
        File.WriteAllBytes(detail,modified);
        File.SetLastWriteTimeUtc(detail,time);
        var revised=w.Preview();
        Test(revised.CanApply&&revised.Stamp!=initial.Stamp&&Blocked(initial)&&Empty(),
            "同路径等长等时详情换字节，拒绝沿用旧预检");
        File.WriteAllBytes(detail,original);
        var planBytes=File.ReadAllBytes(manifest);
        File.Copy(w.FileFor("400001.json"),manifest,true);
        var mixed=w.Preview();
        Test(!mixed.CanApply&&mixed.Items[0].Episodes==5&&mixed.Items[1].Sweep==null&&
            Blocked(initial)&&Blocked(mixed)&&Empty(),"第二番清单错绑，保留首番诊断但不部分写入");
        File.WriteAllBytes(manifest,planBytes);
        var second=initial.Items[1];
        Test(Blocked(initial with{Items=[initial.Items[0]]})&&
            Blocked(initial with{Items=[initial.Items[0],second with{Status="未授权改写"}]})&&Empty(),
            "删减已选番或篡改预览展示行都需重新预检");

        // Titles still match individually, but one provider work cannot belong to two shows.
        var hits=File.ReadAllBytes(search);
        foreach(var file in new[]{search,detail})
            File.WriteAllText(file,File.ReadAllText(file).Replace(b,a));
        var occupied=w.Preview();
        Test(!occupied.CanApply&&occupied.Items.All(x=>x.Status=="同源作品被多番占用")&&Blocked(occupied)&&Empty(),
            "同批两番标题各自匹配却指向同源同作品，整批拦截");
        foreach(var file in new[]{search,detail})
            File.WriteAllText(file,File.ReadAllText(file).Replace(a+".html",a+".html/"));
        var slashed=w.Preview();
        Test(!slashed.CanApply&&slashed.Items.All(x=>x.Status=="同源作品被多番占用")&&Blocked(slashed)&&Empty(),
            "同作品尾斜杠不同仍然拒绝跨番占用");
        using(var separate=new WeekSandbox(temp,fixture)){
            var other=separate.Db;
            other.ImportSourcePage("FSDM",b,1,File.ReadAllText(search));
            other.BindSource(other.SourceCandidates(b,1).Single(),true);
            var sheet=separate.Board();
            var one=other.PreviewWeek(sheet,[sheet.Rows.Single(r=>r.Show==a)],separate.Folder);
            Test(!one.CanApply&&one.Items.Single().Status=="同源作品被多番占用"&&
                Denied<InvalidOperationException>(()=>other.ApplyWeek(one))&&other.SourceCandidates(b,1).Single().Bound&&
                other.SweepHistory(a,1).Length==0,"未选番已占用作品也阻断，保留原有绑定");
        }
        File.WriteAllBytes(search,hits);
        File.WriteAllBytes(detail,original);
        db.MoveSource("AniCh",-1);
        var reordered=w.Preview();
        Test(reordered.CanApply&&Blocked(initial)&&Empty(),"仅调整来源优先顺序也须重新确认");
        db.PinSource(b,1,"FSDM");
        var pinned=w.Preview();
        Test(pinned.CanApply&&pinned.Items.Single(x=>x.Row.Show==b).Sweep!.Routes.All(x=>x.Source=="FSDM")&&
            Blocked(reordered)&&Empty(),"末番固定原站后不可沿用自动选源预览");
        db.PinSource(b,1,"");
        Test(Blocked(reordered)&&Empty(),"解除固定恢复原状也须重新预检");
        var enabled=w.Preview();
        db.EnableSource("FSDM",false);
        db.EnableSource("FSDM",true);
        Test(Blocked(enabled)&&Empty(),"停用后再启用不复用原来的来源授权");
        var ready=w.Preview();
        using(var other=new Store(w.Database)){
            other.SetPermission(b,"tracking",false);
            other.SetPermission(b,"tracking",true);
        }
        Test(Blocked(ready)&&Empty(),"另一连接撤回再开启追踪，恢复表面状态不恢复原同意");
        var fresh=w.Preview();
        Test(db.ApplyWeek(fresh)==6&&Blocked(fresh)&&db.SweepHistory(a,1).Length==1&&
            db.SweepHistory(b,1).Length==1,"刷新后六条线路仅成功写入一次");

        db.StartDrill();
        var preview=w.Preview();
        bool ScheduleBlocked(WeekPreview p)=>Denied<InvalidOperationException>(()=>db.ArmWeek(p,17,40));
        Test(preview.CanArm&&Denied<ArgumentOutOfRangeException>(()=>db.ArmWeek(preview,24,0))&&
            Denied<ArgumentOutOfRangeException>(()=>db.ArmWeek(preview,0,60))&&
            Denied<OperationCanceledException>(()=>db.ArmWeek(preview,17,40,cancelled))&&db.ShelfSchedules().Length==0,
            "非法上海时刻或取消登记不留下任何观察计划");
        File.WriteAllText(detail,"{");
        var broken=w.Preview();
        Test(!broken.CanArm&&ScheduleBlocked(preview)&&ScheduleBlocked(broken)&&db.ShelfSchedules().Length==0&&
            db.SourceRoutes(b,1).Length==4,"已绑定线路详情损坏，禁止混批排期且保留原映射");
        File.WriteAllBytes(detail,original);
        var entry=db.BangumiEntries().Single(x=>x.Id==400002);
        db.SaveBangumiCalendar([entry with{Weekday=1}]);
        Test(ScheduleBlocked(preview)&&db.ShelfSchedules().Length==0,"登记前末番改期不沿用旧星期");
        var changed=w.Preview();
        var ids=db.ArmWeek(changed,17,40);
        var waiting=w.Board();
        Test(ids.Length==6&&db.ShelfSchedules().Count(x=>x.Hit.Show==b&&x.Weekday==1)==3&&
            ScheduleBlocked(changed)&&Denied<OperationCanceledException>(()=>db.CancelWeek(waiting,waiting.Rows,cancelled))&&
            db.ShelfSchedules().Count(x=>x.State=="等待")==6,"改期后只登记一次，取消撤销操作保留全部计划");
        using(var other=new Store(w.Database))other.CancelShelf(ids[^1]);
        Test(Denied<InvalidOperationException>(()=>db.CancelWeek(waiting,waiting.Rows))&&
            db.ShelfSchedules().Count(x=>x.State=="等待")==5,"单条计划已撤销时旧周表不得连带撤销其余五条");
        var latest=w.Board();
        db.Stop();
        db.StartDrill();
        Test(Denied<InvalidOperationException>(()=>db.CancelWeek(latest,latest.Rows))&&ScheduleBlocked(changed)&&
            db.ShelfSchedules().All(p=>p.State!="等待")&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "跨代次旧撤销与旧排期失效，不派发接收或投稿");
        db.Stop();
    }
}
