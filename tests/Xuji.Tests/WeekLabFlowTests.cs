using System.Text.Json;
using Xuji.Core;

public static class WeekLabFlowTests {
    // Progress<T> posts asynchronously; capture the actual producer order instead.
    sealed class Trail:IProgress<WeekLabStep> {
        public readonly List<WeekLabStep> Rows=[];
        public void Report(WeekLabStep step)=>Rows.Add(step);
    }

    public static async Task Run(string worker,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        static string Database(WeekLabResult r)=>Path.Combine(r.Root,"queue","offline.db");
        static string Snapshot(Store db)=>JsonSerializer.Serialize(new{
            db.Control().Intent,db.Control().Generation,Settings=db.Dispatch(),History=db.WeekIntakeHistory(),
            Watches=db.Inbox(),Intakes=db.Intakes(),Renders=db.RenderJobs(),Transfers=db.Transfers(),
            Receipts=db.Deliveries(),Attempts=db.Submissions(),Events=db.Events()
        });
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var token=timeout.Token;
        async Task<(WeekLabResult Result,string Ledger,string Report)> Exercise(bool simulate){
            string mode=simulate?"模拟回查":"仅准备";
            void Test(bool ok,string name)=>check(ok,"实训流程 · "+mode+"："+name);
            var progress=new Trail();
            var result=await WeekLab.RunAsync(Path.GetFullPath(worker),Path.GetFullPath(ffmpeg),simulate,progress,token);
            string[] expected=["准备","联搜","缺集","登记","交接","交接","成片","成片",..(simulate?new[]{"回查"}:Array.Empty<string>()),"停机"];
            Test(result.Simulated==simulate&&progress.Rows.SequenceEqual(result.Steps)&&
                result.Steps.Select(s=>s.Stage).SequenceEqual(expected)&&
                result.Steps.Where(s=>s.Stage is "交接" or "成片").Select(s=>s.Show).SequenceEqual([a,b,a,b]),
                "实际进度与最终步骤逐条相同，按番交接和核验，停机收尾");
            var path=Database(result);
            using var db=new Store(path);
            var batch=db.WeekIntakeHistory().Single();
            Test(db.Control().Intent=="stopped"&&db.Dispatch().Mode==(simulate?WorkMode.Auto:WorkMode.Prepare)&&
                batch is {Pending:0,Handed:2,Shows:2}&&batch.Bound==(simulate?1:0)&&
                db.Inbox().Count==2&&db.Intakes().Count==2&&db.RenderJobs().Count==2&&!db.Jobs().Any()&&
                db.Shows().Count==2&&db.Shows().All(s=>s.Tracking&&s.Download&&s.Upload==(simulate&&s.Id==a)),
                "重开仍停机，调度模式、逐番授权与两条交接记录一致，无占位任务");
            var list=File.ReadAllLines(Path.Combine(result.Root,"合成投递清单.csv"));
            Test(list.Length==3&&list.Contains("WeekA40-S01E03.mp4,1,3,原站 FSDM,本机投递清单")&&
                list.Contains("WeekB40-S01E03.mp4,1,3,xfdmnext,本机投递清单")&&
                result.Clips is [{Show:a,Title:"星港",Episode:3,Provider:"原站 FSDM" or "FSDM"},
                    {Show:b,Title:"云帆",Episode:3,Provider:"xfdmnext",Aid:0,Bvid:""}]&&
                result.Clips[0].Hash!=result.Clips[1].Hash,"投递清单两个来源同集号不混用，成片各有指纹");
            var tail=MediaEngine.Hash(Path.Combine(result.Root,"tail","tail.mp4"));
            foreach(var clip in result.Clips){
                var part=batch.Items.Single(i=>i.Show==clip.Show);
                var intake=db.Intakes().Single(i=>i.Id==part.IntakeId);
                var render=db.RenderJobs().Single(r=>r.Id==intake.RenderId);
                var proof=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
                var input=MediaEngine.Hash(Path.Combine(result.Root,"input",clip.Show+".mp4"));
                var desk=db.ReadDesk(clip.Show,1).Filter("成片记录").Single();
                var bound=simulate&&clip.Show==a;
                Test(part.Bind==bound&&intake.Bind==bound&&part.Provider==clip.Provider&&desk.Origin==clip.Provider&&
                    desk.Submission==(bound?"模拟回读一致":"—")&&desk.IntakeId==intake.Id&&desk.RenderId==render.Id&&
                    intake.Show==clip.Show&&intake.Episode==3&&intake.Digest==input&&MediaEngine.Hash(intake.Source)==input&&
                    MediaEngine.Hash(intake.Local)==input&&proof.SourceHash==input&&proof.TailHash==tail&&
                    render.State=="completed"&&render.Output==clip.Output&&proof.Media.Audio&&proof.Media.Duration>0&&
                    clip.Bytes==new FileInfo(clip.Output).Length&&clip.Hash==MediaEngine.Hash(clip.Output)&&
                    proof.OutputHash==clip.Hash,clip.Title+" 正片、收件副本、尾段、成片、音轨与工作台记录核对");
            }
            var star=result.Clips[0];
            if(simulate){
                var submission=db.Submissions().Single();
                var delivery=db.Deliveries().Single();
                var transfer=db.Transfers().Single();
                var reply=(await new DurableOfflinePlatform(path+".simulated-platform.db")
                    .Find(submission.Account,submission.Attempt,token)).Single();
                Test(submission is {Show:a,State:"accepted",Season:1,Episode:3}&&submission.Version==star.Hash&&
                    delivery is {Show:a,State:"回读一致"}&&delivery.Attempt==submission.Attempt&&delivery.Hash==star.Hash&&
                    delivery.RenderId==transfer.RenderId&&transfer.Total==star.Bytes&&transfer.Percent==100&&
                    reply.Code==0&&reply.Aid>0&&reply.Aid==star.Aid&&reply.Aid==delivery.Aid&&reply.Aid==submission.Aid&&
                    reply.Bvid==star.Bvid&&reply.Bvid==submission.Bvid&&db.SubmissionTrace(submission).Steps.Count(s=>s.Stage=="准备提交")==1,
                    "只星港一次模拟受理，独立回读双编号、版本与传输总字节");
            }else{
                Test(star is {Aid:0,Bvid:""}&&!db.Transfers().Any()&&!db.Deliveries().Any()&&!db.Submissions().Any(),
                    "不产生传输、投稿、回执或模拟编号");
            }
            string report=Path.Combine(result.Root,"实训结果.csv");
            WeekLabReport.Export(report,result);
            var csv=File.ReadAllLines(report);
            Test(csv.Length==3&&!File.ReadAllText(report).Contains(result.Root)&&result.Clips.Select((clip,index)=>{
                var cells=csv[index+1].Split(',');
                return cells.Length==11&&cells[0]=="离线演练（非线上投稿）"&&cells[1]==clip.Show&&cells[2]==clip.Title&&
                    cells[3]=="1"&&cells[4]=="3"&&cells[5]==(index==0?"原站 FSDM":"xfdmnext")&&
                    long.Parse(cells[6])==clip.Bytes&&cells[7]==clip.Hash&&cells[8]==(clip.Aid>0?"模拟受理":"仅出片")&&
                    cells[9]==(clip.Aid>0?clip.Aid.ToString():"")&&cells[10]==clip.Bvid;
            }).All(ok=>ok),"本机报告逐列匹配成片及实际模拟范围，不写本机路径");
            return (result,Snapshot(db),MediaEngine.Hash(report));
        }
        var prepared=await Exercise(false);
        var simulated=await Exercise(true);
        check(prepared.Result.Root!=simulated.Result.Root&&RuntimePaths.Pipe(Database(prepared.Result))!=RuntimePaths.Pipe(Database(simulated.Result))&&
            prepared.Report!=simulated.Report,"实训流程 · 两次演练临时目录、管道和结果报告独立");
        foreach(var run in new[]{prepared,simulated}){
            using var db=new Store(Database(run.Result));
            check(db.Control().Intent=="stopped"&&Snapshot(db)==run.Ledger&&
                MediaEngine.Hash(Path.Combine(run.Result.Root,"实训结果.csv"))==run.Report&&
                run.Result.Clips.All(c=>MediaEngine.Hash(c.Output)==c.Hash),
                "实训流程 · "+(run.Result.Simulated?"模拟库":"仅准备库")+"再次重开不重放，批次、事件、任务与文件指纹不变");
        }
    }
}
