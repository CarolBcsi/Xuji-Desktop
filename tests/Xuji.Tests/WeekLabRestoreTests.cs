using Xuji.Core;

public static class WeekLabRestoreTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"实训还原 · "+name);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token=timeout.Token;
        var run=await WeekLab.RunAsync(Path.GetFullPath(worker),Path.GetFullPath(ffmpeg),true,
            new Progress<WeekLabStep>(),token);
        var root=Directory.CreateDirectory(Path.Combine(temp,"lr-"+Path.GetRandomFileName())).FullName;
        var source=Path.Combine(run.Root,"queue","offline.db");
        var report=Path.Combine(root,"before.csv");
        WeekLabReport.Export(report,run);
        var originals=run.Clips.SelectMany(c=>new[]{c.Output,Path.Combine(run.Root,"input",c.Show+".mp4")})
            .Concat(new[]{report,Path.Combine(run.Root,"tail","tail.mp4"),Path.Combine(run.Root,"合成投递清单.csv")})
            .ToDictionary(path=>path,MediaEngine.Hash);
        var star=run.Clips.Single(c=>c.Show=="WeekA40");
        var before=OfflineBackup.Create(source,Path.Combine(root,"before"));
        static bool Intact(BackupResult snapshot)=>snapshot.Files.Length==2&&
            snapshot.Files.Select(f=>f.Sha256).Distinct().Count()==2&&
            snapshot.Files.All(f=>MediaEngine.Hash(Path.Combine(snapshot.Directory,f.Name))==f.Sha256);
        Test(Intact(before)&&before.Files[0].Intent=="stopped"&&before.Files[0].Tables["offline_submissions"]==1&&
            before.Files[1].Tables["fixture_receipts"]==1&&star.Aid>0&&run.Clips.Single(x=>x.Show=="WeekB40").Aid==0,
            "实训后双库分别封存，主库仅一次提交，配套库仅一笔星港模拟受理");
        var preview=RestoreDrill.Inspect(before.Directory,token);
        Test(preview.Files==2&&preview.Receipts is [{Code:"双库一致",Count:1,Review:false}],
            "试开前由独立快照核对发送边界、版本和唯一回执");
        var history=Directory.CreateDirectory(Path.Combine(root,"history")).FullName;
        var drill=await RestoreDrill.Run(preview,history,token);
        var baseline=OfflineBackup.Verify(drill.Baseline);
        var trial=OfflineBackup.Verify(drill.Trial);
        Test(Intact(baseline)&&Intact(trial)&&baseline.Files[1].Sha256==before.Files[1].Sha256&&
            drill.RestoredGeneration==preview.Generation+1&&drill.TrialGeneration==drill.RestoredGeneration&&
            (await BackupCompare.Compare(drill.Baseline,drill.Trial)).Matched&&
            RestoreReceipts.Read(drill.Trial,token).SequenceEqual(preview.Receipts),
            "隔离还原保留模拟库指纹，仅主库升一代，试开前后双库逐表和回执一致");

        // Never open the sealed pair for writing. Reopen only an independently hash-checked copy.
        var copy=Directory.CreateDirectory(Path.Combine(root,"branch")).FullName;
        foreach(var entry in trial.Files){
            var target=Path.Combine(copy,entry.Name);
            File.Copy(Path.Combine(trial.Directory,entry.Name),target,false);
            if(MediaEngine.Hash(target)!=entry.Sha256)throw new InvalidDataException("试开文件复制不完整。");
        }
        var path=Path.Combine(copy,"offline.db");
        using(var db=new Store(path)){
            var batch=db.WeekIntakeHistory().Single();
            Test(db.Control()==("stopped",drill.TrialGeneration)&&batch is {Bound:1,Pending:0,Handed:2}&&
                batch.Items.Single(i=>i.Bind).Show==star.Show&&db.Intakes().Count==2&&
                db.RenderJobs().Count==2&&db.RenderJobs().All(r=>r.State=="completed"),
                "独立副本保持停机，两个交接号与两份成片完整，不重新排队");
            var attempt=db.Submissions().Single();
            var platform=new DurableOfflinePlatform(path+".simulated-platform.db");
            var receipt=(await platform.Find(attempt.Account,attempt.Attempt,token)).Single();
            Test(attempt.Show==star.Show&&attempt.Version==star.Hash&&attempt.State=="accepted"&&
                receipt.Code==0&&receipt.Aid==star.Aid&&receipt.Bvid==star.Bvid&&
                db.Deliveries().Single() is {State:"回读一致"} delivery&&delivery.Aid==star.Aid&&
                delivery.Attempt==attempt.Attempt&&delivery.Hash==star.Hash&&platform.SubmitCalls==0,
                "只回查副本模拟平台，星港原尝试、双编号及成片摘要相符，未补发");
        }
        using(var reopened=new Store(path)){
            Test(reopened.Control()==("stopped",drill.TrialGeneration)&&!await reopened.PollInbox(token)&&
                reopened.Transfers().Count==1&&reopened.Submissions().Count==1&&!reopened.Jobs().Any()&&
                reopened.Events().Count(e=>e.Kind=="SUBMISSION_SEND_BOUNDARY")==1,
                "再次重开副本未恢复旧等待，仍只有一次传输和发送边界");
        }
        var after=OfflineBackup.Create(source,Path.Combine(root,"after"));
        Test((await BackupCompare.Compare(before.Directory,after.Directory)).Matched&&Intact(before)&&
            await RestoreDrill.Verify(drill.Directory)==drill,"演练原库及配套库逐表未动，试开封存复验一致");
        var repeat=Path.Combine(root,"after.csv");
        WeekLabReport.Export(repeat,run);
        Test(originals.All(p=>MediaEngine.Hash(p.Key)==p.Value)&&MediaEngine.Hash(repeat)==originals[report],
            "合成正片、尾段、成片、投递清单与报告未变，重新核验导出字节一致");
    }
}
