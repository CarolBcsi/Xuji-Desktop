using Xuji.Core;

public static class DrillUpgradeTests {
    public static async Task Run(string temp,Action<bool,string> check){
        const string previous="0.36.0",show="TrialSeries",account="test-only";
        var installed=Store.InstalledVersion;
        var target=installed??"开发版";
        var home=Directory.CreateDirectory(Path.Combine(temp,"upgrade-drill-"+Guid.NewGuid().ToString("N"))).FullName;
        var history=Directory.CreateDirectory(Path.Combine(home,"history")).FullName;
        var backups=Path.Combine(home,"inputs");
        var file=Path.Combine(home,"old.db");
        void Test(bool ok,string name)=>check(ok,$"隔离试升 {target} · {name}");
        using var old=new Store(file);
        old.ActivateRelease(previous);
        old.UpsertLibraryShow(show,"合成演练","",[],"");
        foreach(var permission in new[]{"tracking","download","upload"})old.SetPermission(show,permission,true);
        old.StartDrill();
        old.SeedDrill();
        var control=old.Control();
        var intent=old.BeginOfflineSubmission(account,show,1,1,"sample",control.Generation);
        var lost=old.BeginOfflineSubmission(account,show,1,2,"sample",control.Generation);
        old.MarkSubmissionUnknown(lost.Attempt);
        var submissions=old.Submissions();
        var events=old.Events();
        var source=OfflineBackup.Create(file,backups);
        var preview=RestoreDrill.Inspect(source.Directory);
        Test(preview.Version==previous&&preview.Target==target&&preview.Intent=="simulation"&&
            preview.Generation==control.Generation&&preview.NeedsReview&&intent.Created&&lost.Created,
            "预检旧版标记、运行代次与未决提交");

        var first=await RestoreDrill.Run(preview,history);
        var baseline=RestoreDrill.Inspect(first.Baseline);
        var trial=RestoreDrill.Inspect(first.Trial);
        var changed=installed!=null&&installed!=previous;
        Test(baseline.Version==previous&&baseline.Intent=="stopped"&&baseline.Generation==control.Generation+1&&
            trial.Version==(installed??previous)&&trial.Intent=="stopped"&&
            trial.Generation==baseline.Generation+(changed?1:0)&&trial.NeedsReview,
            changed?"仅试开分支写入新标记并额外停机一次":"仅隔离停机，不更改已有版本标记");
        static long Count(DrillPreview p,string state)=>p.Inventory
            .Where(x=>x.Kind=="模拟投稿"&&x.State==state&&x.Review).Sum(x=>x.Count);
        Test(Count(baseline,"意图未决")==1&&Count(baseline,"结果未知")==1&&
            Count(trial,"意图未决")== (changed?0:1)&&Count(trial,"结果未知")== (changed?2:1),
            changed?"旧意图转待核，既有未知保留":"非升级试开不改原意图和未知结果");

        // Only reopen a disposable copy: Store enables WAL even for a read.
        var copy=Path.Combine(home,"probe.db");
        File.Copy(Path.Combine(first.Trial,"offline.db"),copy,false);
        using(var probe=new Store(copy)){
            var expected=submissions.Select(row=>changed&&row.Attempt==intent.Attempt?row with{State="unknown"}:row);
            Test(probe.Submissions().SequenceEqual(expected)&&probe.Jobs().All(job=>job.State=="paused")&&
                !probe.Tick(control.Generation),"原尝试身份与世代隔离，旧回调不能推进");
            var journal=probe.Events();
            Test(journal.Skip(changed?2:0).SequenceEqual(events)&&(!changed||
                journal.Take(2).Select(x=>x.Kind).SequenceEqual(["RELEASE_STOP","STOP_PENDING"])),
                "仅实际试升追加一次待核和一次停机事件");
            Test(!probe.ActivateRelease(trial.Version)&&probe.Control()==("stopped",trial.Generation)&&
                probe.Events().SequenceEqual(journal),"同版本重开不重升、不追加停机凭据");
            var rejected=false;
            try{probe.ActivateRelease("0.35.0");}catch(InvalidOperationException){rejected=true;}
            Test(rejected&&probe.Control()==("stopped",trial.Generation)&&probe.Events().SequenceEqual(journal),
                "拒绝低版打开，事务不改变原代次和日志");
        }
        var reruns=Directory.CreateDirectory(Path.Combine(home,"reruns")).FullName;
        var second=await RestoreDrill.Run(trial,reruns);
        Test(second.TrialGeneration==trial.Generation+1&&second.RestoredGeneration==second.TrialGeneration&&
            (await BackupCompare.Compare(second.Baseline,second.Trial)).Matched&&
            await RestoreDrill.Verify(first.Directory)==first&&await RestoreDrill.Verify(second.Directory)==second,
            "再次演练只递增隔离代次，同版试开逐表一致，前后两份凭据独立有效");
        Test(old.Control()==control&&old.Events().SequenceEqual(events)&&old.Submissions().SequenceEqual(submissions)&&
            RestoreDrill.Inspect(source.Directory).Revision==preview.Revision,"旧库及输入快照始终不变");

        var futureFile=Path.Combine(home,"future.db");
        using var future=new Store(futureFile);
        const string futureVersion="9999.0.0";
        future.ActivateRelease(futureVersion);
        var newer=OfflineBackup.Create(futureFile,backups);
        if(installed!=null){
            var denied=false;
            try{RestoreDrill.Inspect(newer.Directory);}catch(InvalidOperationException){denied=true;}
            Test(denied&&RestoreDrill.List(history).Length==1&&RestoreDrill.List(reruns).Length==1&&
                OfflineBackup.Verify(newer.Directory).Files[0].Sha256==newer.Files[0].Sha256,
                "发行版预检即阻止高版库降级，未发布额外分支");
        }else{
            var read=RestoreDrill.Inspect(newer.Directory);
            Test(read.Target==target&&read.Version==futureVersion,
                "开发版只展示更高版本，不冒充发行版执行降级");
        }
    }
}
