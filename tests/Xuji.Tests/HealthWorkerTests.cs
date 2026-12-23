using System.Diagnostics;
using Xuji.Core;

public static class HealthWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"日报后台 · "+label);
        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        const string a="WeekA40",b="WeekB40";
        var first=w.FileFor("400001-fsdm-detail.json");
        var second=w.FileFor("400002-fsdm-detail.json");
        long Daily(string show,string path){
            var hit=db.SourceCandidates(show,1).Single(x=>x.Bound&&x.Source=="FSDM");
            var digest=Store.PackDigest(db.PreviewPack(hit,path,"主线",0));
            return db.ArmShelf(hit,path,"主线",0,0,0,0,db.Control().Generation,digest);
        }
        ShelfHealth Row(long id)=>db.ReadHealth().Rows.Single(x=>x.Id==id);
        int[] Episodes(string show)=>db.SourceOptions(show,1).Where(x=>x.Source=="FSDM").Select(x=>x.Episode).Order().ToArray();
        int Polls()=>db.Events().Count(x=>x.Kind=="SHELF_POLL");
        async Task Observe(long target,Action inspect){
            var info=new ProcessStartInfo(Path.GetFullPath(worker)){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            };
            info.ArgumentList.Add("--db");
            info.ArgumentList.Add(w.Database);
            using var child=Process.Start(info)??throw new InvalidOperationException("日报观察进程无法启动。");
            try{
                await RuntimePaths.Send(w.Database,"status");
                var timer=Stopwatch.StartNew();
                while(!child.HasExited&&Row(target).Checked==null&&timer.Elapsed<TimeSpan.FromSeconds(55))
                    await Task.Delay(200);
                if(child.HasExited||Row(target).Checked==null)throw new InvalidOperationException("日报观察未完成。");
                inspect();
                await RuntimePaths.Send(w.Database,"shutdown");
                if(!child.WaitForExit(8000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("日报观察进程未正常停止。");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(w.Database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill();child.WaitForExit(5000);}
                }
            }
        }

        db.ApplyWeek(w.Preview());
        db.StartDrill();
        long generation=db.Control().Generation;
        long one=Daily(a,first),two=Daily(b,second);
        var initial=Row(one);
        Test(one!=two&&db.ReadHealth().Rows.Length==2&&initial.Episodes.SequenceEqual([2,3])&&
             db.ShelfSchedules().All(x=>x.Weekday==0&&x.Hit.Source=="FSDM")&&
             db.ReadHealth().Rows.All(x=>x.Result=="未检查"&&x.Checked==null&&x.Trusted!=null),
             "两部原站每日计划各存独立基线，后台运行前均未检查");
        File.WriteAllText(first,"{");
        File.Copy(w.FileFor("400002-fsdm-update.json"),second,true);
        var digestA=MediaEngine.Hash(first);
        var digestB=MediaEngine.Hash(second);
        await Observe(two,()=>{
            var bad=Row(one);
            var good=Row(two);
            Test(Polls()==2&&bad is {State:"待复核",Current:"未知",CanRepair:false,Next:null}&&bad.Checked!=null&&
                bad.Trusted==initial.Trusted&&bad.Episodes.SequenceEqual([2,3])&&bad.Added.Length==0,
                "独立后台首番检查失败，保留登记时钟与可信集号，不当作无更新");
            Test(good is {State:"等待",Result:"正常更新",Current:"3"}&&good.Trusted==good.Checked&&
                good.Added.SequenceEqual([5])&&Episodes(b).SequenceEqual([1,2,5])&&Episodes(a).Length==0&&
                db.SourceRoutes(a,1).Single(x=>x.Episode==2).Provider=="xfdmnext",
                "同源另一番仍新增第五集，坏线路撤出，第二集回落到简中候选");
            Test(MediaEngine.Hash(first)==digestA&&MediaEngine.Hash(second)==digestB&&db.Control()==("simulation",generation),
                "坏页与更新详情均未被后台改写，未切换运行代次");
        });
        var failed=Row(one);
        var ended=Row(two);
        Test(failed.CanRepair&&ended.State=="已失效"&&ended.Result=="正常更新"&&ended.Next==null&&
            db.ReadHealth().Rows.All(x=>x.State!="等待"),"正常停机仅首番可预检，次番保留原观察结果");
        File.Copy(w.FileFor("400001-fsdm-update.json"),first,true);
        var repair=db.PreviewRepair(failed);
        Test(repair.Added.SequenceEqual([6])&&db.ApplyRepair(repair)==1&&Episodes(a).SequenceEqual([2,3,6])&&
            Row(one) is {State:"已修复",Next:null}&&Row(two).Revision==ended.Revision&&Polls()==2,
            "仅手动恢复首番，新增第六集，不动次番记录或重启旧计划");
        var fixedAt=Row(one).Checked;
        // A fresh second-show slot proves the restarted scheduler ran, not just that time elapsed.
        File.WriteAllText(first,"{");
        db.StartDrill();
        long replacement=Daily(b,second);
        await Observe(replacement,()=>{
            Test(db.Control().Generation>generation&&replacement!=two&&Polls()==3&&Row(replacement).Result=="无新增"&&
                Row(one).Checked==fixedAt&&Row(one).State=="已修复"&&Row(two).Checked==ended.Checked&&
                Episodes(a).SequenceEqual([2,3,6])&&Episodes(b).SequenceEqual([1,2,5]),
                "重启进程仅领取另行授权的新计划，不重读首番再损坏的详情或旧次番计划");
        });
        using var reopened=new Store(w.Database);
        var history=reopened.ReadHealth();
        Test(history.Intent=="stopped"&&history.Rows.Length==3&&history.Rows.All(x=>x.Next==null&&!x.CanRepair)&&
            reopened.Events().Count(x=>x.Kind=="SHELF_REPAIR")==1&&reopened.Shows().All(x=>x.Tracking&&!x.Download&&!x.Upload)&&
            reopened.Jobs().Count==0&&reopened.Inbox().Count==0&&!reopened.MirrorJobs().Any()&&!reopened.Intakes().Any()&&
            !reopened.RenderJobs().Any()&&!reopened.Transfers().Any()&&!reopened.Submissions().Any(),
            "二次退出重开三条记录一笔修复，无等待、收件、渲染或投稿副作用");
    }
}
