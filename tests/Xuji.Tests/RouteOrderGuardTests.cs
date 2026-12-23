using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RouteOrderGuardTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        void Test(bool ok,string label)=>check(ok,"选源保护 · "+label);
        static bool Denied(Action action){
            try{action();return false;}
            catch(InvalidOperationException){return true;}
            catch(ArgumentException){return true;}
        }
        var token=new CancellationToken(true);
        bool Cancelled(Action action){
            try{action();return false;}catch(OperationCanceledException ex){return ex.CancellationToken==token;}
        }
        static int Saved(Store target)=>target.Events().Count(e=>e.Kind=="ROUTE_ORDER");
        var initial=s.Report();
        var global=db.SourceProviders().Select(p=>p.Id).ToArray();
        var order=s.First("FSDM");
        var preview=db.PreviewRouteOrder(initial,order,"");
        order[0]="bad";
        Test(preview.Order.SequenceEqual(s.First("FSDM"))&&preview.Proposed.Rows.Where(r=>r.Changed)
            .Select(r=>r.Episode).SequenceEqual([2])&&preview.Proposed.Rows.Single(r=>r.Episode==2).Source=="FSDM"&&
            initial.Stamp==s.Report().Stamp&&Saved(db)==0,"预览复制草稿，原站优先只改变第二集，原配置与日志不动");
        Test(Denied(()=>db.PreviewRouteOrder(initial,global[..^1],""))&&
            Denied(()=>db.PreviewRouteOrder(initial,[global[1],..global[1..]],""))&&
            Denied(()=>db.PreviewRouteOrder(initial,order,""))&&Denied(()=>db.PreviewRouteOrder(initial,[],"missing")),
            "缺源、重复、夹带未知来源和未知固定源均拒绝");
        Test(Denied(()=>db.ApplyRouteOrder(db.PreviewRouteOrder(initial,[],"")))&&Saved(db)==0,
            "无变化预览不可保存或生成变更记录");
        var fake=initial with{Rows=[initial.Rows[0] with{CanReceive=true,Source="FSDM"},..initial.Rows[1..]]};
        Test(Denied(()=>db.ExplainRoute(fake,1))&&Denied(()=>db.ExplainRoute(preview.Proposed,2))&&
            Denied(()=>db.ExplainRoute(initial,99))&&Denied(()=>db.PreviewRouteOrder(fake,[],"AniCh")),
            "逐集解释不接受伪造结论、未生效预览或不存在的集号");
        Test(Denied(()=>db.ApplyRouteOrder(preview with{Previous=initial with{Show=b}}))&&
            Denied(()=>db.ApplyRouteOrder(preview with{Previous=initial with{Season=2}}))&&
            Denied(()=>db.ApplyRouteOrder(preview with{Proposed=preview.Proposed with{Rows=[]}}))&&
            Denied(()=>db.ApplyRouteOrder(preview with{Pin="AniCh"}))&&
            Denied(()=>db.ApplyRouteOrder(preview with{Order=s.First("AniCh")}))&&
            Denied(()=>db.ApplyRouteOrder(preview with{Stamp=""}))&&initial.Stamp==s.Report().Stamp,
            "确认前换番、换季、删除分集、改固定源或顺序及清空指纹均不写入");
        Test(Cancelled(()=>db.ReadRouteReview(a,1,token))&&Cancelled(()=>db.ExplainRoute(initial,2,token))&&
            Cancelled(()=>db.PreviewRouteOrder(initial,[],"AniCh",token))&&Cancelled(()=>db.ApplyRouteOrder(preview,token))&&
            Saved(db)==0&&initial.Stamp==s.Report().Stamp,"取消信号贯穿清单、解释、预览与保存，不留下配置");

        // Copy the entire SQLite snapshot, including the event history and generation.
        var copy=Path.Combine(Path.GetDirectoryName(s.Database)!,"other-routes.db");
        using(var src=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=s.Database,Pooling=false}.ToString()))
        using(var dst=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=copy,Pooling=false}.ToString())){
            src.Open();dst.Open();src.BackupDatabase(dst);
        }
        using(var other=new Store(copy)){
            var clone=other.ReadRouteReview(a,1);
            Test(clone.Generation==initial.Generation&&clone.Rows.SequenceEqual(initial.Rows)&&clone.Stamp!=initial.Stamp&&
                Denied(()=>other.ApplyRouteOrder(preview))&&Saved(other)==0,"相同代次和分集的资料库副本不能复用原库确认");
        }
        s.Start();
        var running=s.Report();
        Test(running.Intent=="simulation"&&db.ExplainRoute(running,2).Single(x=>x.Winner).Source==s.FlowId&&
            Denied(()=>db.PreviewRouteOrder(running,[],"AniCh"))&&Denied(()=>db.ApplyRouteOrder(preview))&&Saved(db)==0,
            "离线运行中允许核对现有来源，禁止预览或保存修改");
        db.Stop();
        Test(Denied(()=>db.ApplyRouteOrder(preview))&&Saved(db)==0,"停止后也不复用上次运行前的确认");
        using(var peer=new Store(s.Database)){
            var plan=db.PreviewRouteOrder(s.Report(),s.First("FSDM"),"");
            peer.EnableSource("AniCh",false);
            var off=s.Report();
            Test(!off.Sources.Single(x=>x.Id=="AniCh").Enabled&&Denied(()=>db.PreviewRouteOrder(off,[],"AniCh"))&&
                Denied(()=>db.PreviewRouteOrder(off,global.Where(id=>id!="AniCh").ToArray(),"")),
                "停用来源不得固定，也不能从完整排序中删掉");
            peer.EnableSource("AniCh",true);
            Test(Denied(()=>db.ApplyRouteOrder(plan))&&Denied(()=>db.ExplainRoute(plan.Previous,2))&&Saved(db)==0,
                "另一连接停用再启用，原确认与分集解释仍失效");
        }
        var approved=db.PreviewRouteOrder(s.Report(),s.First("FSDM"),"");
        db.ApplyRouteOrder(approved);
        Test(Denied(()=>db.ApplyRouteOrder(approved))&&Saved(db)==1,"同一确认只能保存一次");
        using(var reopened=new Store(s.Database)){
            var season=reopened.ReadRouteReview(a,1);
            Test(season.Policy=="本季顺序"&&season.Sources.Select(x=>x.Id).SequenceEqual(approved.Order)&&
                reopened.SourceRoutes(a,1).Single(r=>r.Episode==2).Source=="FSDM"&&
                reopened.ReadDesk(a,1).Rows.Single(r=>r.Episode==2).Route?.Source=="FSDM",
                "重开资料库后分集清单、实际路由与按季工作台一致");
            Test(reopened.SourceProviders().Select(p=>p.Id).SequenceEqual(global)&&
                reopened.SeasonProviders(a,2).Select(p=>p.Id).SequenceEqual(global)&&
                reopened.SeasonProviders(b,1).Select(p=>p.Id).SequenceEqual(global)&&
                reopened.SourceRoutes(b,1).Single(r=>r.Episode==1).Source==s.FlowId,
                "本季覆盖不改变全局、同番另一季或同季另一番");
            var pin=reopened.PreviewRouteOrder(season,approved.Order,"AniCh");
            reopened.ApplyRouteOrder(pin);
        }
        var pinned=s.Report();
        Test(pinned.Pin=="AniCh"&&pinned.Rows.Where(r=>r.Episode!=5).All(r=>r.Source==""&&!r.Alternative)&&
            pinned.Rows.Single(r=>r.Episode==5).Source=="AniCh"&&db.SourceRoutes(a,1).Single().Episode==5&&
            db.PinnedSource(b,1)==""&&db.PinnedSource(a,2)=="","固定备选后只保留第五集，缺集不擅自回落或改变其他番季");
        db.ApplyRouteOrder(db.PreviewRouteOrder(pinned,[],""));
        var restored=s.Report();
        Test(restored.Policy=="全局顺序"&&restored.Pin==""&&restored.Rows.Select(x=>x.Source)
            .SequenceEqual(initial.Rows.Select(x=>x.Source))&&Saved(db)==3&&db.Inbox().Count==0&&db.Intakes().Count==0&&
            db.RenderJobs().Count==0&&db.Submissions().Count==0,"恢复全局同时解除固定，不创建收件、处理或投稿任务");
    }
}
