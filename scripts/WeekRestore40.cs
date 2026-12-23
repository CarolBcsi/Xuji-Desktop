using Xuji.Core;

public static class WeekRestore40 {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"整周恢复 · "+label);
        var home=Directory.CreateDirectory(Path.Combine(temp,"week-restore-"+Guid.NewGuid().ToString("N"))).FullName;
        using var sandbox=new WeekSandbox(home,fixture);
        var original=sandbox.Db;
        // A non-default order must survive the snapshot, not simply match fresh defaults.
        var defaults=original.SourceProviders().Select(p=>p.Id).ToArray();
        original.MoveSource("AniCh",-1);
        var order=original.SourceProviders().Select(p=>p.Id).ToArray();
        Test(!defaults.SequenceEqual(order)&&original.ApplyWeek(sandbox.Preview())==6,
            "独立双番使用调整后的来源顺序，停止时写入六条映射");
        original.StartDrill();
        var earlier=sandbox.Preview();
        var ids=original.ArmWeek(earlier,19,35);
        var armed=sandbox.Board();
        Test(ids.Length==6&&armed.Rows.Length==2&&armed.Rows.All(r=>r.Waiting==3),
            "原代次各三条等待，本机只做排期不运行观察");
        original.Stop();
        var stopped=sandbox.Board();
        var plans=original.ShelfSchedules();
        var events=original.Events();
        Test(stopped.Intent=="stopped"&&plans.Length==6&&plans.All(p=>p.State=="已失效"&&p.Last==null),
            "停机封存前六条计划均已失效且从未领取");

        var snapshot=OfflineBackup.Create(sandbox.Database,Path.Combine(home,"backup"));
        var preview=RestoreDrill.Inspect(snapshot.Directory);
        var history=Directory.CreateDirectory(Path.Combine(home,"history")).FullName;
        var drill=RestoreDrill.Run(preview,history).GetAwaiter().GetResult();
        var baseline=OfflineBackup.Verify(drill.Baseline);
        var trial=OfflineBackup.Verify(drill.Trial);
        Test(drill.RestoredGeneration==stopped.Generation+1&&drill.TrialGeneration==drill.RestoredGeneration&&
             baseline.Files[0].Intent=="stopped"&&trial.Files[0].Intent=="stopped"&&
             BackupCompare.Compare(drill.Baseline,drill.Trial).GetAwaiter().GetResult().Matched,
             "正式还原流程仅隔离代次，同版试开逐表一致，非系统安装或跨版本升级");
        var tables=trial.Files[0].Tables;
        Test(tables["bangumi_calendar"]==2&&tables["bangumi_binding"]==2&&tables["source_page"]==6&&
             tables["shelf_schedule"]==6&&tables["source_sweep_log"]==4,
             "试开封存件保留两条名单、两组归属、六组分集、六条计划和四笔历史");

        // Never let Store, start/stop or WAL touch either sealed branch.
        var branch=Directory.CreateDirectory(Path.Combine(home,"probe")).FullName;
        foreach(var entry in trial.Files){
            var dest=Path.Combine(branch,entry.Name);
            File.Copy(Path.Combine(trial.Directory,entry.Name),dest,false);
            if(MediaEngine.Hash(dest)!=entry.Sha256)throw new InvalidDataException("试开副本哈希异常。");
        }
        var path=Path.Combine(branch,"offline.db");
        using(var db=new Store(path)){
            var board=db.ReadWeek(1);
            Test(board.Generation==drill.TrialGeneration&&board.Stamp!=stopped.Stamp&&
                 board.Rows.SequenceEqual(stopped.Rows)&&db.BangumiFor(a)==400001&&db.BangumiFor(b)==400002&&
                 board.Filter(3,"","已关联").Single().Show==a&&board.Filter(7,"","已关联").Single().Show==b,
                 "恢复周表保留周三星港与周日云帆，原周表版本失效");
            Test(db.SourceProviders().Select(p=>p.Id).SequenceEqual(order)&&
                 new[]{a,b}.All(show=>db.SourceRoutes(show,1).SequenceEqual(original.SourceRoutes(show,1))&&
                    db.SweepHistory(show,1).SequenceEqual(original.SweepHistory(show,1))&&
                    db.SweepHistory(show,1).Select(h=>h.Action).SequenceEqual(["登记观察","写入联搜"])),
                 "自定义源序、逐集优选与两番写入及排期历史均可追溯");
            Test(db.ShelfSchedules().SequenceEqual(plans)&&board.Rows.All(r=>r.Waiting==0),
                 "试开不激活已停机计划，不重写排期时间或历史");
            db.StartDrill();
            static bool Refused(Action action){
                try{action();return false;}catch(InvalidOperationException){return true;}
            }
            var generation=db.Control().Generation;
            Test(Refused(()=>db.ArmWeek(earlier,19,35))&&Refused(()=>db.CancelWeek(armed,armed.Rows))&&
                 !db.PollShelf(new DateTimeOffset(2026,4,1,19,36,0,TimeSpan.FromHours(8)),generation)&&
                 !db.PollShelf(new DateTimeOffset(2026,4,5,19,36,0,TimeSpan.FromHours(8)),generation)&&
                 db.ShelfSchedules().SequenceEqual(plans),
                 "新代次拒绝旧排期与撤销授权，跨两个原时槽均不领取");
            db.Stop();
        }
        using var reopened=new Store(path);
        Test(reopened.Control().Intent=="stopped"&&reopened.ShelfSchedules().SequenceEqual(plans)&&
             reopened.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload)&&reopened.Intakes().Count==0&&
             reopened.MirrorJobs().Length==0&&reopened.Inbox().Count==0&&reopened.RenderJobs().Count==0&&
             reopened.Submissions().Count==0&&reopened.Jobs().Count==0,
             "再次重开不放宽权限，不生成模拟任务、收件、镜像、渲染或投稿");
        Test(sandbox.Board().Stamp==stopped.Stamp&&original.Events().SequenceEqual(events)&&
             RestoreDrill.Inspect(snapshot.Directory).Revision==preview.Revision&&
             RestoreDrill.Verify(drill.Directory).GetAwaiter().GetResult()==drill,
             "原合成库、输入快照、还原与试开封存记录均保持一致");
    }
}
