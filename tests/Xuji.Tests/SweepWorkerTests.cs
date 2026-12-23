using System.Diagnostics;
using Xuji.Core;

public static class SweepWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"联搜独立 Worker · "+label);
        const string show="Sweep38";
        var root=Directory.CreateDirectory(Path.Combine(temp,"sweep-worker-"+Guid.NewGuid().ToString("N"))).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"queue")).FullName,"offline.db");
        string Input(string leaf)=>Path.Combine(folder,leaf);
        foreach(var file in Directory.GetFiles(fixture,"*.json"))File.Copy(file,Input(Path.GetFileName(file)));
        using var db=new Store(path);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        db.UpsertLibraryShow(show,"星港","星港",[],"");
        db.SetPermission(show,"tracking",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Input("calendar.json"))));
        db.BindBangumi(show,380001);
        // Put the source which will fail first, so a later successful poll proves isolation.
        var af=RouteSandbox.PreferRice(db);
        int moves=Array.FindIndex(db.SourceProviders(),p=>p.Id=="AniCh");
        for(int i=0;i<moves;i++)db.MoveSource("AniCh",-1);
        SweepPreview Preview()=>db.PreviewSweep(show,1,Input("sweep.json"));
        var first=Preview();
        Test(first.CanApply&&!first.CanArm&&first.Rows.First().Source=="AniCh"&&db.ApplySweep(first)==3&&
            db.SourceRoutes(show,1).Select(x=>x.Episode).SequenceEqual([1,2,3,4,5])&&db.Control().Intent=="stopped",
            "停止时写入三源映射，只启用追踪，来源顺序独立于清单");
        var previous=db.SourceRoutes(show,1);
        // Keep the consumer detached until the batch and files are ready. Never invoke PollShelf here.
        db.StartDrill();
        var stale=db.ArmSweep(Preview(),0,0,0);
        db.Stop();
        db.StartDrill();
        var active=Preview();
        Test(active.CanArm&&!active.CanApply&&active.Rows.Count(r=>r.Schedule)==3&&stale.Length==3,
            "停止后已到期未领取的三条计划过期，重新预览才能再次登记");
        var ids=db.ArmSweep(active,0,0,0);
        ShelfSchedule[] Plans()=>db.ShelfSchedules().Where(x=>ids.Contains(x.Id)).OrderBy(x=>x.Id).ToArray();
        bool StaleIntact()=>db.ShelfSchedules().Count(x=>stale.Contains(x.Id)&&x.State=="已失效"&&x.Last==null)==3;
        Test(ids.Length==3&&ids.Distinct().Count()==3&&Plans().Select(x=>x.Hit.Source).SequenceEqual(["AniCh",af,"FSDM"])&&
            Plans().All(x=>x.Last==null&&x.State=="等待"&&x.Generation==active.Generation)&&StaleIntact()&&!Preview().CanArm,
            "同代次一次登记三条独立观察，按优先级排队且不能重复登记");
        File.WriteAllText(Input("anich-detail.json"),"{");
        File.Copy(Input("xfdmnext-update.json"),Input("xfdmnext-detail.json"),true);
        File.Copy(Input("fsdm-update.json"),Input("fsdm-detail.json"),true);
        var hashes=Directory.GetFiles(folder).ToDictionary(file=>file,file=>MediaEngine.Hash(file));
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new InvalidOperationException("离线观察后台未能启动。");
        try{
            await RuntimePaths.Send(path,"status");
            var watch=Stopwatch.StartNew();
            while(!child.HasExited&&Plans().Any(x=>x.Last==null)&&watch.Elapsed<TimeSpan.FromSeconds(60))
                await Task.Delay(200);
            var plans=Plans();
            Test(!child.HasExited&&db.Control()==("simulation",active.Generation)&&plans.All(x=>x.Last!=null)&&
                plans[0].State=="待复核"&&plans.Skip(1).All(x=>x.State=="等待")&&StaleIntact(),
                "独立后台实际领取三份到期详情，首源损坏仅暂停本源，旧代次没有领取");
            var polls=db.Events().Where(e=>e.Kind=="SHELF_POLL").OrderBy(e=>e.Id).ToArray();
            Test(polls.Length>=3&&polls.First().Detail.StartsWith("#"+ids[0]+" · ")&&
                ids.Skip(1).All(id=>polls.Any(e=>e.Detail.StartsWith("#"+id+" · ")&&e.Detail.Contains("新增 1 集"))),
                "损坏源记录在先，随后两个好源各记录一集新增");
            var after=db.SourceRoutes(show,1);
            Test(after.Select(x=>x.Episode).SequenceEqual([1,2,3,4,6,7])&&
                after.Single(x=>x.Episode==6) is {Line:"简中",Original:6} six&&six.Source==af&&
                after.Single(x=>x.Episode==7) is {Source:"FSDM",Original:7}&&
                previous.Where(r=>r.Source!="AniCh").All(after.Contains)&&after.All(x=>!x.Attachment),
                "新增第六集来自指定简中线路，第七集来自原站；撤下坏源第五集，保留原线路身份");
            Test(hashes.All(pair=>MediaEngine.Hash(pair.Key)==pair.Value)&&db.Shows().Single() is {Tracking:true,Download:false,Upload:false},
                "后台只读本地快照，未提升接收及上传权限");
            await RuntimePaths.Send(path,"stop");
            File.Copy(Path.Combine(fixture,"anich-detail.json"),Input("anich-detail.json"),true);
            File.WriteAllText(Input("fsdm-detail.json"),"{");
            await RuntimePaths.Send(path,"run-queue");
            // Observe over a complete four-second scheduler tick after a real stop and restart.
            await Task.Delay(5200);
            Test(!child.HasExited&&db.Control().Generation>active.Generation&&Plans().Count(x=>x.State=="已失效")==2&&
                Plans()[0].State=="待复核"&&StaleIntact()&&db.SourceRoutes(show,1).SequenceEqual(after)&&
                db.Events().Count(e=>e.Kind=="SHELF_POLL")==polls.Length,
                "停止再启动跨过调度周期，过期计划不读坏页、修复文件不擅自恢复");
            await RuntimePaths.Send(path,"shutdown");
            Test(child.WaitForExit(6000)&&child.ExitCode==0&&db.Control().Intent=="stopped","后台正常退出并持久停机");
            var review=Preview();
            Test(!review.CanApply&&review.Rows.Single(x=>x.Source=="AniCh").Status=="绑定待核",
                "修复详情后不能通过联搜批量覆盖待核线路");
            using var reopened=new Store(path);
            Test(reopened.SourceRoutes(show,1).SequenceEqual(after)&&!reopened.Jobs().Any()&&!reopened.Inbox().Any()&&
                !reopened.MirrorJobs().Any()&&!reopened.Intakes().Any()&&!reopened.RenderJobs().Any()&&
                !reopened.Transfers().Any()&&!reopened.Submissions().Any()&&!reopened.Deliveries().Any(),
                "重开保留联搜结果，未生成标签、镜像、收件、渲染、传输或投稿");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(5000)){child.Kill();child.WaitForExit(5000);}
            }
        }
    }
}
