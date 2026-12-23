using Xuji.Core;

public static class WeekLabCancelTests {
    // Progress<T> posts asynchronously. Cancel on the reporting thread instead,
    // so we verify a precise checkpoint rather than racing the next copy.
    sealed class Inline(Action<WeekLabStep> report):IProgress<WeekLabStep> {
        public void Report(WeekLabStep value)=>report(value);
    }

    public static async Task Run(string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"实训取消 · "+name);
        worker=Path.GetFullPath(worker);
        ffmpeg=Path.GetFullPath(ffmpeg);
        string[] stages=["准备","联搜","缺集","登记","交接"];
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async Task<string> Until(string stage,bool simulate){
            using var stop=new CancellationTokenSource();
            var steps=new List<WeekLabStep>();
            if(stage=="")stop.Cancel();
            var progress=new Inline(row=>{
                steps.Add(row);
                if(row.Stage==stage)stop.Cancel();
            });
            try{
                await WeekLab.RunAsync(worker,ffmpeg,simulate,progress,stop.Token);
                throw new InvalidDataException("实训未响应取消："+stage);
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            if(stage==""){
                Test(steps.Count==0,"启动前已取消，不报告任何演练步骤");
                return "";
            }
            var root=steps.First().Detail;
            if(!steps.Select(s=>s.Stage).SequenceEqual(stages.Take(Array.IndexOf(stages,stage)+1))||
                !roots.Add(root)||!Directory.Exists(root)||!Path.GetFileName(root).StartsWith("xuji-week-lab-")||
                stage=="交接"&&steps.Last().Show!="WeekA40")
                throw new InvalidDataException("演练目录或取消边界不符："+stage);
            return root;
        }
        static string Db(string root)=>Path.Combine(root,"queue","offline.db");
        static bool EmptyDrop(string root)=>!Directory.EnumerateFileSystemEntries(Path.Combine(root,"drop")).Any();
        static bool Stopped(Store db)=>db.Control().Intent=="stopped"&&!db.Jobs().Any()&&
            !db.Transfers().Any()&&!db.Submissions().Any()&&!db.Deliveries().Any();

        await Until("",true);
        var ready=await Until("准备",true);
        Test(!File.Exists(Db(ready))&&EmptyDrop(ready)&&File.Exists(Path.Combine(ready,"input","WeekA40.mp4")),
            "准备完成即取消，保留隔离合成件，不开库或投递");
        var mapped=await Until("联搜",true);
        using(var db=new Store(Db(mapped))){
            Test(Stopped(db)&&db.ReadWeek(1).Rows.Count(x=>x.Bound)==2&&!db.Discoveries(DateTimeOffset.UtcNow).Any()&&
                db.Shows().All(x=>!x.Download&&!x.Upload)&&!db.Inbox().Any()&&EmptyDrop(mapped),
                "联搜后取消保留两番关联，未核准库存、提升权限或登记");
        }
        var scanned=await Until("缺集",true);
        using(var db=new Store(Db(scanned))){
            Test(Stopped(db)&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0&&
                new[]{"WeekA40","WeekB40"}.All(id=>{
                    var d=db.ReadEpisodeEvidence("FSDM",id,1,DateTimeOffset.UtcNow).Detail;
                    return d.Episodes.Except(d.Local).SequenceEqual([3]);
                })&&!db.WeekIntakeHistory().Any()&&
                !db.Events().Any(e=>e.Kind=="SIMULATION_START")&&EmptyDrop(scanned),
                "核对缺集后取消，两条缺口不触发后台启动或登记");
        }
        var enrolled=await Until("登记",true);
        using(var db=new Store(Db(enrolled))){
            var batch=db.WeekIntakeHistory().Single();
            Test(Stopped(db)&&batch is {Bound:1,Handed:0,Pending:0}&&batch.Items.Length==2&&
                batch.Items.All(i=>i.Status=="已失效")&&!db.Intakes().Any()&&EmptyDrop(enrolled),
                "已授权星港时取消整批，两份等待失效，无投递或模拟受理");
            Test(!db.StartOffline(batch.Generation,false)&&!await db.PollInbox(default)&&Stopped(db),
                "重开后拒绝旧运行代次，不恢复已取消的等待");
        }
        // First handoff may already have triggered rendering. Exercise prepare-only
        // mode to require zero publication regardless of the machine's throughput.
        var partial=await Until("交接",false);
        using(var db=new Store(Db(partial))){
            var batch=db.WeekIntakeHistory().Single();
            var intake=db.Intakes().Single();
            var delivered=Directory.EnumerateFiles(Path.Combine(partial,"drop")).Single();
            Test(Stopped(db)&&batch is {Bound:0,Handed:1,Pending:0}&&intake.Show=="WeekA40"&&
                batch.Items.Single(i=>i.Show=="WeekA40").IntakeId==intake.Id&&
                batch.Items.Single(i=>i.Show=="WeekB40").Status=="已失效",
                "首集交接后取消保留星港交接号，云帆等待失效，重开仍停机");
            Test(Path.GetFileName(delivered)=="WeekA40-S01E03.mp4"&&MediaEngine.Hash(delivered)==intake.Digest&&
                intake.Digest==MediaEngine.Hash(Path.Combine(partial,"input","WeekA40.mp4"))&&
                !await db.PollInbox(default)&&db.Intakes().Count==1&&Stopped(db),
                "已投递副本与合成件一致，未复制第二集，轮询不追加任务或受理");
        }
    }
}
