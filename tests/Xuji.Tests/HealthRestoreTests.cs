using Xuji.Core;

public static class HealthRestoreTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"日报恢复 · "+label);
        static bool Denied(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        var home=Directory.CreateDirectory(Path.Combine(temp,"health-restore-"+Guid.NewGuid().ToString("N"))).FullName;
        using var w=new WeekSandbox(home,fixture);
        var db=w.Db;
        db.ApplyWeek(w.Preview());
        db.StartDrill();
        var generation=db.Control().Generation;
        long Arm(string show,string file){
            var hit=db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
            var digest=Store.PackDigest(db.PreviewPack(hit,file,"主线",0));
            return db.ArmShelf(hit,file,"主线",0,0,19,35,generation,digest);
        }
        var file=w.FileFor("400001-fsdm-detail.json");
        var update=w.FileFor("400001-fsdm-update.json");
        var id=Arm("WeekA40",file);
        var first=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        File.Copy(update,file,true);
        Test(db.PollShelf(first,generation)&&db.ReadHealth().Rows.Single().Added.SequenceEqual([6]),
            "隔离库取得第二、三、六集的可信快照，仅第六集新增");
        File.WriteAllText(file,"{");
        Test(db.PollShelf(first.AddDays(1),generation)&&db.ReadHealth().Rows.Single() is
            {Result:"待复核",Current:"未知",Previous:"3"},"次日损坏，当前结果未知，历史可信数保留");
        var second=Arm("WeekB40",w.FileFor("400002-fsdm-detail.json"));
        db.Stop();
        File.Copy(update,file,true);
        var stopped=db.ReadHealth();
        var original=stopped.Rows.Single(x=>x.Id==id);
        var repair=db.PreviewRepair(original);
        var plans=db.ShelfSchedules();
        var otherRoutes=db.SourceRoutes("WeekB40",1);
        var events=db.Events();
        var hash=MediaEngine.Hash(file);
        Test(original.CanRepair&&repair.Episodes.SequenceEqual([2,3,6])&&
            stopped.Rows.Single(x=>x.Id==second) is {State:"已失效",Result:"未检查"},
            "停机后只预检第一部，不启用第二部尚未执行的计划");

        var snapshot=OfflineBackup.Create(w.Database,Path.Combine(home,"before"));
        var preview=RestoreDrill.Inspect(snapshot.Directory);
        var inventory=RestoreInventory.Read(snapshot.Directory).Where(x=>x.Kind=="观察日报").ToArray();
        Test(inventory.Length==2&&inventory.Single(x=>x.State=="待复核") is {Review:true,Count:1}&&
             inventory.Single(x=>x.State=="未检查") is {Review:false,Count:1},
             "还原清单将待复核与未检查分组，仅前者需人工复核");

        // Never open a sealed backup via Store. A same-generation copy isolates the
        // database-origin check from the independently tested generation fence.
        string CopyBranch(BackupResult source,string name){
            var dir=Directory.CreateDirectory(Path.Combine(home,name)).FullName;
            foreach(var item in source.Files){
                var target=Path.Combine(dir,item.Name);
                File.Copy(Path.Combine(source.Directory,item.Name),target);
                if(MediaEngine.Hash(target)!=item.Sha256)throw new InvalidDataException("核对副本哈希不符。");
            }
            return Path.Combine(dir,"offline.db");
        }
        using(var copy=new Store(CopyBranch(snapshot,"same-generation"))){
            var clone=copy.ReadHealth();
            Test(clone.Generation==stopped.Generation&&clone.Rows.Single(x=>x.Id==id) is {CanRepair:false}&&
                Denied(()=>copy.PreviewRepair(original))&&Denied(()=>copy.ApplyRepair(repair))&&
                copy.Events().SequenceEqual(events)&&copy.ShelfSchedules().SequenceEqual(plans),
                "相同代次和文件内容也不得在异地库沿用原库预检或修复授权");
        }
        var history=Directory.CreateDirectory(Path.Combine(home,"history")).FullName;
        var drill=RestoreDrill.Run(preview,history).GetAwaiter().GetResult();
        var trial=OfflineBackup.Verify(drill.Trial);
        Test(drill.RestoredGeneration==stopped.Generation+1&&drill.TrialGeneration==drill.RestoredGeneration&&
             trial.Files[0].Tables["shelf_health"]==2&&trial.Files[0].Tables["shelf_schedule"]==2&&
             BackupCompare.Compare(drill.Baseline,drill.Trial).GetAwaiter().GetResult().Matched&&
             RestoreInventory.Read(drill.Trial).Where(x=>x.Kind=="观察日报").SequenceEqual(inventory),
             "隔离还原仅递增一次代次，同版试开保留两项观察、日报分组及逐表证据");
        var path=CopyBranch(trial,"trial-copy");
        using(var branch=new Store(path)){
            var report=branch.ReadHealth();
            var failed=report.Rows.Single(x=>x.Id==id);
            Test(report.Intent=="stopped"&&report.Generation==drill.TrialGeneration&&
                 failed is {CanRepair:false,Current:"未知",Previous:"3",Next:null}&&
                 failed.Episodes.SequenceEqual([2,3,6])&&failed.Trusted==first&&failed.Checked==first.AddDays(1)&&
                 report.Rows.Single(x=>x.Id==second) is {Result:"未检查",Checked:null,Next:null},
                 "试开保留最后可信时间和非连续集号，不把未检查或坏页当作无新增");
            Test(Denied(()=>branch.PreviewRepair(failed))&&Denied(()=>branch.ApplyRepair(repair))&&
                 branch.SourceOptions("WeekA40",1).All(x=>x.Source!="FSDM")&&
                 branch.SourceRoutes("WeekB40",1).SequenceEqual(otherRoutes),
                 "试开禁止从旧路径修复并保持问题线路撤出，不损坏另一部的选源");
            branch.StartDrill();
            Test(!branch.PollShelf(first.AddDays(2),branch.Control().Generation)&&branch.ShelfSchedules().SequenceEqual(plans),
                 "另行启动隔离队列也不会复活原观察计划");
            branch.Stop();
        }
        using var reopened=new Store(path);
        Test(reopened.Control().Intent=="stopped"&&reopened.ReadHealth().Rows.All(x=>!x.CanRepair)&&
             reopened.Intakes().Count==0&&reopened.Inbox().Count==0&&reopened.RenderJobs().Count==0&&
             reopened.Submissions().Count==0&&reopened.Jobs().Count==0,
             "再次打开试开副本不提权、不收件、不渲染、不投稿");
        var after=OfflineBackup.Create(w.Database,Path.Combine(home,"after"));
        var diff=BackupCompare.Compare(snapshot.Directory,after.Directory).GetAwaiter().GetResult();
        if(!diff.Matched)throw new InvalidDataException(diff.Report());
        Test(diff.Matched&&
             db.Events().SequenceEqual(events)&&db.PreviewRepair(original).Stamp==repair.Stamp&&
             MediaEngine.Hash(file)==hash&&RestoreDrill.Inspect(snapshot.Directory).Revision==preview.Revision&&
             RestoreDrill.Verify(drill.Directory).GetAwaiter().GetResult()==drill,
             "原演练库逐表一致，预检未消费，输入及封存记录未变化");
    }
}
