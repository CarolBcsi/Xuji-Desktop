using Xuji.Core;
static class IntakeTests {
 public static async Task Run(string[] args,string root,Action<bool,string> check){
    var home=Directory.CreateDirectory(Path.Combine(root,"xuji-chunks-"+Guid.NewGuid().ToString("N"))).FullName;
    var db=Path.Combine(home,"offline.db");
    var source=Directory.CreateDirectory(Path.Combine(root,"fixtures")).FullName;
    var main=Path.Combine(source,"source.mp4");
    var tail=Path.Combine(source,"tail.mp4");
    foreach(var target in new[]{main,tail})await MediaEngine.Run(args[2],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=470:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",target]);
    var digest=MediaEngine.Hash(main);
    using var s=new Store(db);
    var now=DateTimeOffset.UtcNow.AddMinutes(-2);
    SiteDetail row=new("offlineQ","演示番",2,"日本",2,"ok",[1,2,3,4,5,6],[1,2,4],[],[],[]);
    SiteScan scan=new("offline","main",now,[1,2,3,4,5,6,7],[row]);
    s.RecordScan(scan,now);s.ConfirmDiscovery("offline","offlineQ",2,now);
    s.SetPermission("offlineQ","tracking",true);s.SetPermission("offlineQ","download",true);
    s.SetPermission("offlineQ","upload",true);s.ConfigureEncoder(args[2]);s.StartDrill();
    var gap=s.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==3);
    var id=s.AddIntake(gap,main,tail,true);
    check(s.AddIntake(gap,main,tail,true)==id&&s.Intakes().Count==1,"same episode single persistent intake");
    var task=s.Intakes().Single();
    Directory.CreateDirectory(Path.GetDirectoryName(task.Local)!);
    var bytes=File.ReadAllBytes(main);var prefix=bytes.Length/2;
    File.WriteAllBytes(task.Local+".part",bytes[..prefix]);
    s.SetScopePaused("preparation","",true);
    check(!await s.ProcessIntake(default)&&!File.Exists(task.Local),"pause prevents publishing partial file");
    s.SetScopePaused("preparation","",false);
    s.ConfigureChunkPlan(true,1);
    s.Stop();
    var start=new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(args[1])){UseShellExecute=false,CreateNoWindow=true};
    start.ArgumentList.Add("--db");start.ArgumentList.Add(db);
    using var worker=System.Diagnostics.Process.Start(start)!;
    try{
        await RuntimePaths.Send(db,"status");await Task.Delay(500);
        check(s.Intakes().Single().State=="queued"&&!File.Exists(task.Local),"startup leaves pending intake stopped");
        await RuntimePaths.Send(db,"run-queue");
        for(int i=0;i<150;i++){
            if(s.Deliveries().Any(x=>x.State=="回读一致")||s.Intakes().Single().State=="review")break;
            await Task.Delay(200);
        }
        task=s.Intakes().Single();
        check(task.State=="ready"&&task.Resumed==prefix&&MediaEngine.Hash(task.Local)==digest&&task.FirstSeen==gap.FirstSeen,"resumed verified media preserves first wait and source hash");
        check(s.RenderJobs().Single().State=="completed"&&s.Submissions().Single().Episode==3&&s.Deliveries().Single().State=="回读一致","offline discovery to actual render to simulated receipt without restart");
        check(!s.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==3)&&MediaEngine.Hash(main)==digest,"local completion retires gap without changing original");
        var merged=s.Discoveries(DateTimeOffset.UtcNow).Single();
        check(merged.Gaps==""&&merged.Local=="4 / 4"&&merged.Rendered=="1 / 3"&&merged.Eligible==2,"trusted local and rendered sets merge immediately");
        var cache=s.ChunkEntries().Single();
        check(cache.Result=="待回收"&&cache.Intake==task.Id&&cache.Released==0,"08-46 进程 验片与模拟回读后临时分片仍待到期");
        // Advance only this fixture's deadline; do not touch the system clock or invoke cleanup directly.
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=db,Pooling=false}.ToString())){
            connection.Open();using var sql=connection.CreateCommand();sql.CommandText="UPDATE chunk_plan SET due=1 WHERE enabled=1";
            if(sql.ExecuteNonQuery()!=1)throw new InvalidOperationException("no chunk plan");
        }
        for(var i=0;i<95&&s.ChunkSettings().Rounds==0;i++)await Task.Delay(200);
        var ended=s.ChunkEntries().Single();
        check(ended.Result=="已回收"&&ended.Released>0&&s.ChunkSettings().Rounds==1,"08-46 进程 独立 Worker 自动领取到期计划并记录分配减少");
        check(MediaEngine.Hash(main)==digest&&MediaEngine.Hash(task.Local)==digest&&s.Deliveries().Single().State=="回读一致","08-46 进程 原件、副本、模拟交付结果保留");
        s.ConfigureChunkPlan(false);
        await RuntimePaths.Send(db,"shutdown");check(worker.WaitForExit(6000),"intake worker stopped");
    }finally{if(!worker.HasExited){try{await RuntimePaths.Send(db,"shutdown");}catch{}if(!worker.WaitForExit(5000))worker.Kill();}}
    s.StartDrill();
    var next=s.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==5);
    var second=s.AddIntake(next,main,tail,false);
    var bad=s.Intakes().Single(x=>x.Id==second);
    Directory.CreateDirectory(Path.GetDirectoryName(bad.Local)!);
    File.WriteAllBytes(bad.Local+".part",[0,0,0,1]);
    await s.ProcessIntake(default);
    check(s.Intakes().Single(x=>x.Id==second).State=="review"&&!File.Exists(bad.Local),"bad prefix retained for review never promoted");
    var third=s.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==6);
    var missing=Path.Combine(source,"removed.mp4");File.Copy(main,missing);
    var last=s.AddIntake(third,missing,tail,false);
    File.Delete(missing);
    await s.ProcessIntake(default);
    var failed=s.Intakes().Single(x=>x.Id==last);
    check(failed.State=="retry"&&failed.Due>DateTimeOffset.UtcNow&&failed.FirstSeen==third.FirstSeen&&failed.Failures==1,"missing source backs off retaining first wait");
    check(!await s.ProcessIntake(default),"retry deadline prevents busy polling");
    File.Copy(main,missing);s.RetryIntake(last);
    s.RecordScan(scan with{Captured=DateTimeOffset.UtcNow.AddSeconds(-1),Entries=[row with{Published=[6]}]},DateTimeOffset.UtcNow);
    check(!await s.ProcessIntake(default)&&s.RenderJobs().Count==1,"new public evidence blocks stale intake");
    var quiet=Path.Combine(source,"silent.mp4");
    await MediaEngine.Run(args[2],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x180:rate=24","-t","1","-c:v","libx264","-pix_fmt","yuv420p",quiet]);
    s.RecordScan(scan with{Captured=DateTimeOffset.UtcNow,Entries=[row with{Episodes=[1,2,3,4,5,6,7],Published=[6]}]},DateTimeOffset.UtcNow);
    var silent=s.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==7);
    var stale=s.Control().Generation;s.Stop();s.StartDrill();
    bool held=false;try{s.AddIntake(silent,quiet,tail,false,stale);}catch(InvalidOperationException){held=true;}
    check(held,"stale selection cannot enqueue across stop");
    var sid=s.AddIntake(silent,quiet,tail,false);
    s.SetPermission("offlineQ","download",false);
    check(!await s.ProcessIntake(default),"permission revocation stops queued copy");
    s.SetPermission("offlineQ","download",true);
    await s.ProcessIntake(default);
    var rejected=s.Intakes().Single(x=>x.Id==sid);
    check(rejected.State=="review"&&!File.Exists(rejected.Local)&&File.Exists(rejected.Local+".part")&&s.RenderJobs().Count==1,"silent video retained without publication or render");
    s.Stop();
    using var lanes=new Store(Path.Combine(root,"mode-intake.db"));
    lanes.RecordScan(scan,now);
    lanes.ConfirmDiscovery("offline","offlineQ",2,now);
    lanes.SetPermission("offlineQ","tracking",true);lanes.SetPermission("offlineQ","download",true);
    lanes.SetPermission("offlineQ","upload",true);lanes.ConfigureEncoder(args[2]);
    lanes.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));lanes.StartDrill();
    var available=lanes.DiscoveryQueue(DateTimeOffset.UtcNow);
    var firstId=lanes.AddIntake(available.Single(x=>x.Episode==3),main,tail,true);
    var newId=lanes.AddIntake(available.Single(x=>x.Episode==5),tail,main,true);
    var normal=lanes.PreviewDispatch(lanes.Dispatch());
    var holes=lanes.PreviewDispatch(new(WorkMode.Auto,PriorityMode.Gaps));
    check(normal.First().TaskId==newId&&holes.First().TaskId==firstId,"priority preview places new episodes first or gaps first without changing membership");
    await lanes.ProcessIntake(default);
    check(lanes.Intakes().Single(x=>x.Id==newId).State=="ready","prepare mode actually receives tail-first");
    await lanes.ProcessIntake(default);
    lanes.Stop();lanes.SetDispatch(new(WorkMode.Render,PriorityMode.Gaps));lanes.StartDrill();
    await RenderQueueRunner.RunOne(Path.Combine(root,"mode-intake.db"),default);
    var chosen=lanes.Intakes().Single(x=>x.Id==firstId);
    check(lanes.RenderJobs().Single(x=>x.State=="completed").Id==chosen.RenderId,"render-only mode follows selected gap priority with actual FFmpeg");
    lanes.BindReadyIntakes();
    check(lanes.Deliveries().Count==0&&lanes.Submissions().Count==0,"render-only does not bind or submit");
    lanes.Stop();lanes.SetDispatch(new(WorkMode.Stock,PriorityMode.Normal));lanes.StartDrill();
    lanes.BindReadyIntakes();
    var sim=new MemoryPlatform();
    await lanes.ProcessDelivery(sim,default);
    check(sim.SubmitCalls==1&&lanes.Submissions().Single().Episode==3&&lanes.ClaimRender()==null&&lanes.RenderJobs().Count(x=>x.State=="queued")==1,
        "stock submits finished episode without touching remaining render");
    lanes.Stop();
 }
}
