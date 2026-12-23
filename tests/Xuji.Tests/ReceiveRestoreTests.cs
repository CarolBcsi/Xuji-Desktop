using Xuji.Core;

public static class ReceiveRestoreTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"周收件恢复 · "+label);
        static bool Denied(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        var root=Directory.CreateDirectory(Path.Combine(temp,"wr-"+Path.GetRandomFileName())).FullName;
        string Branch(BackupResult backup,string label){
            var folder=Directory.CreateDirectory(Path.Combine(root,label)).FullName;
            foreach(var file in backup.Files){
                var target=Path.Combine(folder,file.Name);
                File.Copy(Path.Combine(backup.Directory,file.Name),target);
                if(MediaEngine.Hash(target)!=file.Sha256)throw new InvalidDataException("恢复试开副本校验不符。");
            }
            return Path.Combine(folder,"offline.db");
        }
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var hash=MediaEngine.Hash(s.Tail);
        db.EnrollWeek(s.Preview(),["WeekA40"]);
        var first=db.WeekIntakeHistory().Single();
        var live=OfflineBackup.Create(s.Database,Path.Combine(root,"live"));
        using(var peer=new Store(Branch(live,"peer"))){
            var foreign=peer.WeekIntakeHistory().Single();
            Test(peer.Control()==db.Control()&&foreign.Items.SequenceEqual(first.Items)&&foreign.Stamp!=first.Stamp&&
                Denied(()=>db.CancelWeekIntake(foreign))&&Denied(()=>peer.CancelWeekIntake(first))&&
                db.WeekIntakeHistory().Single().Pending==2&&peer.WeekIntakeHistory().Single().Pending==2,
                "同代次相同成员的两份库不能互用批次撤销确认");
        }
        Test(db.CancelInbox(first.Items.Single(i=>i.Show=="WeekB40").Id),
            "停机前仅撤销未绑定的一番，另一番留待恢复检查");
        db.Stop();
        var stopped=db.WeekIntakeHistory().Single();
        var events=db.Events();
        Test(stopped is {Pending:0,Bound:1,Handed:0}&&stopped.Items.Single(i=>i.Bind).Status=="已失效"&&
            stopped.Items.Single(i=>!i.Bind).Status=="已取消"&&Denied(()=>db.CancelWeekIntake(first)),
            "停机区分失效等待和已取消项，不将过期授权解释为可操作");
        var before=OfflineBackup.Create(s.Database,Path.Combine(root,"before"));
        var preview=RestoreDrill.Inspect(before.Directory);
        var inventory=preview.Inventory.Where(i=>i.Kind=="本地收件").ToArray();
        Test(inventory.Length==2&&inventory.Single(i=>i.State=="已失效") is {Count:1,Review:true}&&
            inventory.Single(i=>i.State=="已取消") is {Count:1,Review:false},
            "还原清单按收件状态区分复核要求，历史取消不冒充待处理");
        var history=Directory.CreateDirectory(Path.Combine(root,"history")).FullName;
        var drill=RestoreDrill.Run(preview,history).GetAwaiter().GetResult();
        var trial=OfflineBackup.Verify(drill.Trial);
        var tables=trial.Files[0].Tables;
        Test(drill.RestoredGeneration==preview.Generation+1&&drill.TrialGeneration==drill.RestoredGeneration&&
            tables["week_intake"]==1&&tables["week_intake_member"]==2&&tables["shelf_receipt"]==2&&
            BackupCompare.Compare(drill.Baseline,drill.Trial).GetAwaiter().GetResult().Matched&&
            RestoreInventory.Read(drill.Trial).Where(i=>i.Kind=="本地收件").SequenceEqual(inventory),
            "隔离还原只升一代，试开保持批次、双成员、双线路凭据及清单一致");
        var path=Branch(trial,"test");
        using(var branch=new Store(path)){
            var batch=branch.WeekIntakeHistory().Single();
            Test(branch.Control()==("stopped",drill.TrialGeneration)&&batch.Id==first.Id&&batch.Created==first.Created&&
                batch.Generation==first.Generation&&batch.Items.SequenceEqual(stopped.Items)&&
                Denied(()=>branch.CancelWeekIntake(first))&&Denied(()=>branch.CancelWeekIntake(batch)),
                "试开停机保留原始批次、时刻、来源和绑定明细，不能继续撤销");
            branch.StartDrill();
            Test(!branch.PollInbox(CancellationToken.None).GetAwaiter().GetResult()&&
                branch.WeekIntakeHistory().Single().Items.SequenceEqual(stopped.Items),
                "另行启动试开分支也不会重新接收旧代次的文件");
            branch.Stop();
        }
        using var reopened=new Store(path);
        Test(reopened.Control().Intent=="stopped"&&reopened.WeekIntakeHistory().Single().Pending==0&&
            reopened.Intakes().Count==0&&reopened.RenderJobs().Count==0&&reopened.Submissions().Count==0&&
            reopened.Jobs().Count==0,"重开试验分支，无自动收件、渲染、投稿或标签任务");
        var after=OfflineBackup.Create(s.Database,Path.Combine(root,"after"));
        Test(BackupCompare.Compare(before.Directory,after.Directory).GetAwaiter().GetResult().Matched&&
            db.Events().SequenceEqual(events)&&MediaEngine.Hash(s.Tail)==hash&&!Directory.EnumerateFileSystemEntries(s.Folder).Any()&&
            RestoreDrill.Verify(drill.Directory).GetAwaiter().GetResult()==drill,
            "回查原库逐表记录、事件、测试尾段与投递目录未动，演练封存复验一致");
    }
}
