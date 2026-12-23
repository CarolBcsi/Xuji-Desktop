using Xuji.Core;

public static class DrillTests {
    sealed class ProgressSink(Action report) : IProgress<string> {
        public void Report(string message){
            if(!string.IsNullOrWhiteSpace(message))report();
        }
    }
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"drill-e2e-"+Guid.NewGuid().ToString("N"))).FullName;
        var root=Directory.CreateDirectory(Path.Combine(home,"history".PadRight(Math.Max(7,139-home.Length),'x'))).FullName;
        var file=Path.Combine(home,"live.db");
        void Test(bool value,string label)=>check(value,"隔离恢复 · "+label);
        static string[] Hashes(string folder)=>Directory.GetFiles(folder,"*",SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(f=>Path.GetRelativePath(folder,f)+":"+MediaEngine.Hash(f)).ToArray();
        BackupResult Backup()=>OfflineBackup.Create(file,Path.Combine(home,"copies"));
        using var live=new Store(file);
        var empty=Backup();
        const string account="test-only",show="DrillExample";
        live.UpsertLibraryShow(show,"合成演练","",[],"");
        foreach(var permission in new[]{"tracking","download","upload"})live.SetPermission(show,permission,true);
        live.StartDrill();
        live.SeedDrill();
        var jobs=live.Jobs();
        var control=live.Control();
        var platform=new DurableOfflinePlatform(file+".simulated-platform.db");
        var flow=new SubmissionCoordinator(live,platform);
        var accepted=await flow.Execute(account,show,1,1,"sample",control.Generation);
        platform.LoseNextResponse=true;
        var lost=await flow.Execute(account,show,1,2,"sample",control.Generation);
        live.BeginOfflineSubmission(account,show,1,3,"sample",control.Generation);
        Test(accepted.State=="accepted"&&lost.State=="unknown"&&platform.SubmitCalls==2&&
            jobs.Count==3&&jobs.All(x=>x.State=="ready"),"模拟受理、丢响应和发送前意图并存");
        var source=Backup();
        var snapshot=source.Directory;
        var hashes=Hashes(snapshot);
        var preview=RestoreDrill.Inspect(snapshot);
        Test(preview.Files==2&&preview.Intent=="simulation"&&preview.Generation==control.Generation&&
            preview.Bytes==source.Files.Sum(x=>x.Bytes)&&preview.RequiredBytes>=preview.Bytes&&
            preview.Tables==source.Files.Sum(x=>x.Tables.Count)&&preview.Version=="未标记"&&
            preview.Target==(Store.InstalledVersion??"开发版"),"预检两库、表数、空间、实际运行意图和目标版本");
        Test(preview.NeedsReview&&preview.Receipts.Length==3&&preview.Receipts.All(x=>x.Count==1)&&
            preview.Receipts.Single(x=>x.Code=="未决有回执").Review&&
            preview.Receipts.Single(x=>x.Code=="未提交待核").Review&&
            !preview.Receipts.Single(x=>x.Code=="双库一致").Review,"受理与两类未决不得混合核销");

        using(var stop=new CancellationTokenSource()){
            bool cancelled=false;
            try{await RestoreDrill.Run(preview,root,stop.Token,new ProgressSink(stop.Cancel));}
            catch(OperationCanceledException){cancelled=true;}
            Test(stop.IsCancellationRequested&&cancelled&&RestoreDrill.List(root).Length==0&&
                Hashes(snapshot).SequenceEqual(hashes),"进度回调取消，不发布记录，不改变源快照");
        }
        var result=await RestoreDrill.Run(preview,root);
        Test(result.SourceRevision==preview.Revision&&result.Target==preview.Target&&result.NeedsReview&&
            RestoreDrill.List(root).SequenceEqual([result.Directory]),"取消后重试成功，发布记录保留未决标记和来源修订");
        var baseline=OfflineBackup.Verify(result.Baseline);
        var trial=OfflineBackup.Verify(result.Trial);
        Test(result.RestoredGeneration==control.Generation+1&&
            result.TrialGeneration==result.RestoredGeneration+(Store.InstalledVersion==null?0:1)&&
            baseline.Files[0].Intent=="stopped"&&baseline.Files[0].Generation==result.RestoredGeneration&&
            trial.Files[0].Intent=="stopped"&&trial.Files[0].Generation==result.TrialGeneration,
            "隔离停机代次与首次发行标记代次分别生效");
        Test((await BackupCompare.Compare(snapshot,result.Baseline,true)).Matched&&
            baseline.Files[1].Sha256==source.Files[1].Sha256&&
            RestoreInventory.Read(result.Trial).Any(x=>x.Kind=="演练任务"&&x.State=="已暂停"&&x.Count==jobs.Count),
            "还原逐表核对、模拟平台原样保留、试开仍暂停");
        Test(new[]{result.Baseline,result.Trial}.All(x=>preview.Receipts.SequenceEqual(RestoreReceipts.Read(x)))&&
            live.Control()==control&&jobs.SequenceEqual(live.Jobs())&&platform.SubmitCalls==2&&
            hashes.SequenceEqual(Hashes(snapshot)),"双分支保留待查回执，不重投，不回写原库或快照");

        // Keep both valid snapshots intact, but replace the chosen directory with another valid backup.
        var published=Hashes(result.Directory);
        var saved=Path.Combine(home,"original");
        Directory.Move(snapshot,saved);
        Test(await RestoreDrill.Verify(result.Directory)==result&&Hashes(result.Directory).SequenceEqual(published),
            "源快照不在原位时独立只读复核，不产生新文件");
        Directory.Move(empty.Directory,snapshot);
        var stale=false;
        try{await RestoreDrill.Run(preview,root);}
        catch(Exception e)when(e is InvalidOperationException or InvalidDataException or IOException){stale=true;}
        Test(stale&&RestoreDrill.List(root).SequenceEqual([result.Directory])&&Hashes(saved).SequenceEqual(hashes),
            "同路径换成另一份有效快照后，过时预检不得继续");
        var next=RestoreDrill.Inspect(snapshot);
        var second=await RestoreDrill.Run(next,root);
        var history=RestoreDrill.List(root);
        Test(next.Files==1&&!next.NeedsReview&&!second.NeedsReview&&second.SourceRevision!=result.SourceRevision&&
            history.Length==2&&history.Contains(result.Directory)&&history.Contains(second.Directory)&&
            await RestoreDrill.Verify(second.Directory)==second&&Hashes(result.Directory).SequenceEqual(published),
            "刷新预检后单库可演练，与双库记录并存，不覆盖历史");
    }
}
