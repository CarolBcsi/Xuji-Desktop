using Xuji.Core;

public static class RouteRestoreTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"选源还原 · "+label);
        static bool Rejected(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        static bool Idle(Store db)=>db.Control().Intent=="stopped"&&!db.Jobs().Any()&&
            !db.Inbox().Any()&&!db.Intakes().Any()&&!db.MirrorJobs().Any()&&!db.RenderJobs().Any()&&
            !db.Submissions().Any()&&!db.ShelfSchedules().Any();
        const string a="WeekA40",b="WeekB40";
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var root=Directory.CreateDirectory(Path.Combine(temp,"rr-"+Path.GetRandomFileName())).FullName;
        var snapshots=Path.Combine(root,"snap");
        var original=OfflineBackup.Create(s.Database,snapshots);
        var order=s.First("FSDM");
        s.Db.ApplyRouteOrder(s.Db.PreviewRouteOrder(s.Report(),order,""));
        s.Db.ApplyRouteOrder(s.Db.PreviewRouteOrder(s.Db.ReadRouteReview(b,1),[],"AniCh"));
        var prior=s.Report();
        var pending=s.Db.PreviewRouteOrder(prior,[],"");
        var archive=OfflineBackup.Create(s.Database,snapshots);
        var file=OfflineBackup.Verify(archive.Directory).Files.Single();
        Test(!original.Files.Single().Tables.ContainsKey("route_order")&&file.Tables["route_order"]==1&&
            file.Tables["source_page"]==6&&file.Generation==prior.Generation&&file.Intent=="stopped",
            "新旧快照区分无本季配置和一条本季覆盖，完整保留双番六路映射");
        // A later change to the live fixture must not leak into either snapshot.
        s.Db.ApplyRouteOrder(pending);
        s.Db.ApplyRouteOrder(s.Db.PreviewRouteOrder(s.Db.ReadRouteReview(b,1),[],""));
        var live=s.Report();
        string Restore(BackupResult snapshot,string name){
            var isolated=OfflineBackup.Restore(snapshot.Directory,Path.Combine(root,"restored"));
            var entry=OfflineBackup.Verify(isolated.Directory).Files.Single();
            var branch=Path.Combine(root,name+".db");
            File.Copy(Path.Combine(isolated.Directory,entry.Name),branch,false);
            if(MediaEngine.Hash(branch)!=entry.Sha256)throw new InvalidDataException("分支复制不完整。");
            return branch;
        }
        using(var old=new Store(Restore(original,"old"))){
            Test(Idle(old)&&old.ReadRouteReview(a,1).Policy=="全局顺序"&&old.SourceRoutes(a,1)[1].Source==s.FlowId&&
                old.SourceRoutes(b,1).Length==4&&!OfflineBackup.Inspect(Path.Combine(root,"old.db")).Tables.ContainsKey("route_order"),
                "无覆盖表的快照还原后沿用全局优先级，核对分集不补写配置");
        }
        var path=Restore(archive,"local");
        using(var branch=new Store(path)){
            var report=branch.ReadRouteReview(a,1);
            Test(Idle(branch)&&report.Generation==prior.Generation+1&&report.Policy=="本季顺序"&&
                report.Sources.Select(x=>x.Id).SequenceEqual(order)&&report.Rows.SequenceEqual(prior.Rows)&&
                branch.ReadDesk(a,1).Rows.Single(x=>x.Episode==2).Route?.Source=="FSDM",
                "还原后保持停机且升一代，星港顺序、逐集结果与原站优选完整保留");
            Test(branch.PinnedSource(b,1)=="AniCh"&&branch.SourceRoutes(b,1).Single() is {Episode:4,Source:"AniCh"}&&
                branch.ReadRouteReview(b,1).Rows.Count(x=>x.Source=="")==3&&branch.PinnedSource(b,2)=="",
                "还原保留云帆固定备选，缺集不切源、不跨季");
            Test(Rejected(()=>branch.ApplyRouteOrder(pending))&&Rejected(()=>branch.ExplainRoute(prior,2))&&
                branch.ReadRouteReview(a,1).Stamp==report.Stamp&&Idle(branch),
                "原库预览和解释在还原库失效，不改变策略或产生任务");
            branch.ApplyRouteOrder(branch.PreviewRouteOrder(report,order,"FSDM"));
        }
        using(var reopened=new Store(path)){
            Test(Idle(reopened)&&reopened.PinnedSource(a,1)=="FSDM"&&reopened.SourceRoutes(a,1).Length==2&&
                reopened.PinnedSource(b,1)=="AniCh"&&reopened.Events().Count(e=>e.Kind=="ROUTE_ORDER")==3,
                "还原分支重新确认可独立保存，重开仍停机且未重放变更");
        }
        Test(s.Report().Stamp==live.Stamp&&live.Policy=="全局顺序"&&s.Db.PinnedSource(b,1)==""&&Idle(s.Db)&&
            OfflineBackup.Verify(archive.Directory).Files.Single().Sha256==file.Sha256&&
            OfflineBackup.Verify(original.Directory).Files.Single().Sha256==original.Files.Single().Sha256,
            "分支改动未污染测试原库和前后两份封存快照");
    }
}
