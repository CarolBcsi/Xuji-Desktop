using System.Diagnostics;
using Xuji.Core;

public static class WeekWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"整周独立 Worker · "+label);
        const string a="WeekA40",b="WeekB40";
        using var sample=new WeekSandbox(temp,fixture);
        var db=sample.Db;
        var path=sample.Database;
        var before=sample.Preview();
        Test(before.CanApply&&db.ApplyWeek(before)==6&&db.SourceRoutes(a,1).Length==5&&
            db.SourceRoutes(b,1).Length==4&&db.Control().Intent=="stopped",
            "停机写入两部六条映射，重合集号各自归属，不启动队列");
        db.StartDrill();
        var old=db.ArmWeek(sample.Preview(),0,0);
        var plans=db.ShelfSchedules();
        Test(old.Length==6&&plans.Count(x=>x.Hit.Show==a&&x.Weekday==3)==3&&
            plans.Count(x=>x.Hit.Show==b&&x.Weekday==7)==3&&plans.All(x=>x.Last==null),
            "原始两部番各三条计划分别落在周三、周日，尚未交给后台");
        db.Stop();

        // Only the sandbox calendar changes. The real Worker must find its own
        // due slots, using Shanghai local time (never change the PC clock).
        var local=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        int today=local.DayOfWeek==DayOfWeek.Sunday?7:(int)local.DayOfWeek;
        db.SaveBangumiCalendar(db.BangumiEntries().Select(x=>x with{Weekday=today}).ToArray());
        db.StartDrill();
        var generation=db.Control().Generation;
        var ids=db.ArmWeek(sample.Preview(),0,0);
        ShelfSchedule[] Current()=>db.ShelfSchedules().Where(x=>ids.Contains(x.Id)).ToArray();
        bool OldUntouched()=>db.ShelfSchedules().Count(x=>old.Contains(x.Id)&&x.State=="已失效"&&x.Last==null)==6;
        Test(ids.Distinct().Count()==6&&Current().All(x=>x.Weekday==today&&x.Generation==generation&&
            x.Last==null&&x.State=="等待")&&OldUntouched()&&sample.Board().Rows.All(r=>r.Waiting==3),
            "临时日历换为上海当日，重新确认六条到期计划，原代次计划保留失效记录");
        string Input(string name)=>sample.FileFor(name);
        var broken=Input("400001-anich-detail.json");
        var original=File.ReadAllBytes(broken);
        File.WriteAllText(broken,"{");
        foreach(string subject in new[]{"400001","400002"})
            File.Copy(Input(subject+"-fsdm-update.json"),Input(subject+"-fsdm-detail.json"),true);
        var hashes=Directory.GetFiles(sample.Folder).ToDictionary(x=>x,MediaEngine.Hash);
        int PollCount()=>db.Events().Count(e=>e.Kind=="SHELF_POLL");
        async Task WithWorker(Func<Process,Task> observe){
            var start=new ProcessStartInfo(Path.GetFullPath(worker)){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new InvalidOperationException("整周观察后台启动失败。");
            try{
                await RuntimePaths.Send(path,"status");
                await observe(child);
                await RuntimePaths.Send(path,"shutdown");
                if(!child.WaitForExit(8000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("整周观察后台未正常停止。");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill();child.WaitForExit(5000);}
                }
            }
        }
        await WithWorker(async child=>{
            var watch=Stopwatch.StartNew();
            while(!child.HasExited&&Current().Any(x=>x.Last==null)&&watch.Elapsed<TimeSpan.FromSeconds(70))
                await Task.Delay(200);
            var active=Current();
            Test(!child.HasExited&&db.Control()==("simulation",generation)&&active.Length==6&&
                active.All(x=>x.Last!=null&&x.Last.Value.TimeOfDay==TimeSpan.Zero)&&
                OldUntouched()&&PollCount()==6,
                "独立后台只领取本代六条观察，各自记录上海零点时槽一次");
            Test(active.Single(x=>x.State=="待复核").Hit is {Show:a,Source:"AniCh"}&&
                active.Count(x=>x.State=="等待")==5&&active.Single(x=>x.Hit is {Show:b,Source:"AniCh"}).State=="等待"&&
                active.Count(x=>x.Hit.Source=="FSDM"&&x.Note.Contains("新增 1 集"))==2,
                "星港备源坏页仅冻结该番该源，云帆同源正常，两番原站各新增一集");
            var mapA=db.SourceRoutes(a,1);
            var mapB=db.SourceRoutes(b,1);
            Test(mapA.Select(x=>x.Episode).SequenceEqual([1,2,3,4,6])&&mapA.Last() is {Source:"FSDM",Original:6}&&
                mapB.Select(x=>x.Episode).SequenceEqual([1,2,3,4,5])&&mapB.Last() is {Source:"FSDM",Original:5}&&
                mapB.Single(x=>x.Episode==4).Source=="AniCh"&&mapA.Concat(mapB).All(x=>!x.Attachment),
                "星港第六集和云帆第五集归属正确，撤下坏线路独占集，观察不变成附件");
            var board=sample.Board();
            Test(board.Rows.Single(x=>x.Show==a).Waiting==2&&board.Rows.Single(x=>x.Show==b).Waiting==3&&
                hashes.All(x=>MediaEngine.Hash(x.Key)==x.Value),
                "周表按番显示剩余等待数，独立后台没有改写快照");
        });
        var after=Current();
        Test(after.Count(x=>x.State=="已失效")==5&&sample.Board().Rows.All(r=>r.Waiting==0)&&OldUntouched(),
            "退出后台后全季无等待项，停机持久保留已过期观察");
        File.WriteAllBytes(broken,original);
        var review=sample.Preview();
        Test(!review.CanApply&&review.Items.Single(x=>x.Row.Show==a).Sweep!.Rows
                .Single(r=>r.Source=="AniCh").Status=="绑定待核",
            "修复输入不自动解除待核线路，也不允许整周写入覆盖");
        File.WriteAllText(Input("400002-fsdm-detail.json"),"{");
        await WithWorker(async child=>{
            await RuntimePaths.Send(path,"run-queue");
            await Task.Delay(5500);
            Test(!child.HasExited&&db.Control().Intent=="simulation"&&db.Control().Generation>generation&&
                PollCount()==6&&OldUntouched()&&Current().SequenceEqual(after)&&
                db.SourceRoutes(b,1).Last().Episode==5&&db.SourceRoutes(a,1).All(r=>r.Episode!=5),
                "独立进程重开再运行跨调度周期，修复页与新增坏页均不复用旧观察授权");
        });
        using var reopened=new Store(path);
        Test(reopened.Control().Intent=="stopped"&&reopened.Shows().Count==2&&
            reopened.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload)&&
            !reopened.Jobs().Any()&&!reopened.MirrorJobs().Any()&&!reopened.Inbox().Any()&&
            !reopened.Intakes().Any()&&!reopened.RenderJobs().Any()&&!reopened.Deliveries().Any()&&
            !reopened.Transfers().Any()&&!reopened.Submissions().Any(),
            "两次退出后重开仍停机，仅追踪，无标签任务、镜像、收件、渲染、模拟传输或投稿");
    }
}
