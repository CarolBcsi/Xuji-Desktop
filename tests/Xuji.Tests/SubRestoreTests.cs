using Xuji.Core;

public static class SubRestoreTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40",table="episode_subscription";
        void Test(bool ok,string name)=>check(ok,"分集恢复 · "+name);
        static bool Refused(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        static bool Idle(Store db)=>db.Control().Intent=="stopped"&&!db.Inbox().Any()&&
            !db.Intakes().Any()&&!db.MirrorJobs().Any()&&!db.RenderJobs().Any()&&
            !db.Submissions().Any()&&!db.Jobs().Any()&&!db.ShelfSchedules().Any();
        using var box=new RouteSandbox(temp,fixture,ffmpeg);
        var root=Directory.CreateDirectory(Path.Combine(temp,"sr-"+Path.GetRandomFileName())).FullName;
        var snapshots=Path.Combine(root,"snap");
        string Branch(BackupResult snapshot,string name){
            var restored=OfflineBackup.Restore(snapshot.Directory,Path.Combine(root,"restore"));
            var file=OfflineBackup.Verify(restored.Directory).Files.Single();
            var path=Path.Combine(root,name+".db");
            File.Copy(Path.Combine(restored.Directory,file.Name),path,false);
            if(MediaEngine.Hash(path)!=file.Sha256)throw new InvalidDataException("订阅分支复制失败。");
            return path;
        }
        var db=box.Db;
        db.ApplyRouteOrder(db.PreviewRouteOrder(box.Report(),box.First("FSDM"),""));
        db.ApplyRouteOrder(db.PreviewRouteOrder(db.ReadRouteReview(b,1),[],"AniCh"));
        var old=OfflineBackup.Create(box.Database,snapshots);
        db.ApplySubscription(db.PreviewSubscription(db.ReadSubscription(a,1),"只追","9+,2,1"));
        db.ApplySubscription(db.PreviewSubscription(db.ReadSubscription(b,1),"跳过","4,6+"));
        var before=db.ReadSubscription(a,1);
        var pending=db.PreviewSubscription(before,"全季","");
        var current=OfflineBackup.Create(box.Database,snapshots);
        var saved=OfflineBackup.Verify(current.Directory).Files.Single();
        Test(!old.Files.Single().Tables.ContainsKey(table)&&saved.Tables[table]==2&&saved.Tables["source_page"]==6&&
            saved.Intent=="stopped"&&saved.Generation==before.Generation,"两次快照区分旧库和双番分集范围，保留六路映射");
        db.ApplySubscription(pending);
        var live=db.ReadSubscription(a,1);
        var previousPath=Branch(old,"prev");
        using(var previous=new Store(previousPath)){
            var sheet=previous.ReadSubscription(a,1);
            Test(Idle(previous)&&sheet.Rule.Mode=="全季"&&sheet.Rows.Length==5&&sheet.Rows.All(x=>x.Included)&&
                previous.Subscription(b,1).Mode=="全季"&&previous.PinnedSource(b,1)=="AniCh"&&
                !OfflineBackup.Inspect(previousPath).Tables.ContainsKey(table),
                "旧快照按全季读取，固定来源不等于分集过滤，核对不补写订阅表");
        }
        var branchPath=Branch(current,"branch");
        using(var branch=new Store(branchPath)){
            var restored=branch.ReadSubscription(a,1);
            Test(Idle(branch)&&restored.Generation==before.Generation+1&&restored.Rule==EpisodeRule.Parse("只追","1-2,9+")&&
                restored.Rows.Where(r=>r.Included).Select(r=>r.Episode).SequenceEqual([1,2])&&
                branch.SourceRoutes(a,1).Single(x=>x.Episode==2).Source=="FSDM"&&branch.Subscription(a,2).Mode=="全季",
                "还原后停机升代，星港只追范围和本季原站优先共同保留，不跨季");
            Test(restored.Rows.Length==5&&!restored.Rule.Includes(8)&&restored.Rule.Includes(9)&&
                restored.Rule.Includes(99999)&&restored.Rows.All(r=>!r.CanReceive),
                "未来集起点仍有效，但不虚构未发现的集号或收件资格");
            var other=branch.ReadSubscription(b,1);
            Test(other.Rule==EpisodeRule.Parse("跳过","4,6+")&&other.Rows.Single(r=>r.Episode==4) is {Included:false,CanReceive:false}&&
                branch.PinnedSource(b,1)=="AniCh"&&branch.SourceRoutes(b,1).Single() is {Source:"AniCh",Episode:4},
                "云帆跳过第四集后仍保留该集固定备选的观察记录");
            Test(Refused(()=>branch.ApplySubscription(pending))&&Refused(()=>branch.PreviewSubscription(before,"跳过","2"))&&
                branch.ReadSubscription(a,1).Stamp==restored.Stamp&&Idle(branch),
                "原库清单和确认均不能套用到恢复分支");
            branch.ApplySubscription(branch.PreviewSubscription(restored,"只追","3,9+"));
        }
        using(var reopened=new Store(branchPath)){
            Test(Idle(reopened)&&reopened.Subscription(a,1)==EpisodeRule.Parse("只追","3,9+")&&
                reopened.Subscription(b,1)==EpisodeRule.Parse("跳过","4,6+")&&
                reopened.Events().Count(e=>e.Kind=="EPISODE_SUBSCRIPTION")==3,
                "独立分支重新确认后重开不重放变更，不产生任务");
        }
        Test(Idle(db)&&db.ReadSubscription(a,1).Stamp==live.Stamp&&live.Rule.Mode=="全季"&&
            OfflineBackup.Verify(old.Directory).Files.Single().Sha256==old.Files.Single().Sha256&&
            OfflineBackup.Verify(current.Directory).Files.Single().Sha256==saved.Sha256,
            "恢复分支的订阅修改不污染原测试库和两份封存快照");
    }
}
