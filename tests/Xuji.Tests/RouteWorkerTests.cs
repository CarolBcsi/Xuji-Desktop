using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

public static class RouteWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"选源后台 · "+label);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        var root=Directory.CreateDirectory(Path.Combine(temp,"route-"+Guid.NewGuid().ToString("N"))).FullName;
        await WeekLabAssets.PrepareRenderAsync(root,DateTimeOffset.UtcNow,ffmpeg,ct);
        // Give the independent gap A3 two eligible routes. Edit the temporary copy only.
        var sources=Directory.CreateDirectory(Path.Combine(root,"overlap")).FullName;
        foreach(var file in Directory.GetFiles(fixture,"*.json"))
            File.Copy(file,Path.Combine(sources,Path.GetFileName(file)));
        var detail=Path.Combine(sources,"400001-xfdmnext-detail.json");
        var doc=JsonNode.Parse(File.ReadAllText(detail))!;
        var line=doc["payload"]!["sources"]!.AsArray().Single(x=>x!["name"]!.GetValue<string>()=="简中")!;
        line["episodes"]!.AsArray().Insert(2,new JsonObject{["title"]="第3集"});
        File.WriteAllText(detail,doc.ToJsonString());
        using var s=new RouteSandbox(temp,sources,ffmpeg);
        var db=s.Db;
        var clip=Path.Combine(root,"input",a+".mp4");
        File.Copy(Path.Combine(root,"tail","tail.mp4"),s.Tail,true);
        var inputHash=MediaEngine.Hash(clip);
        var tailHash=MediaEngine.Hash(s.Tail);
        var plan=db.PreviewRouteOrder(s.Report(),s.First("FSDM"),"",ct);
        Test(plan.Previous.Rows.Single(r=>r.Episode==3).Source==s.FlowId&&
            plan.Proposed.Rows.Single(r=>r.Episode==3) is {Source:"FSDM",Changed:true}&&
            db.SourceRoutes(a,1).Single(r=>r.Episode==3) is {Provider:"xfdmnext",Alternatives:1},
            "同一缺集命中两路，预览替换星港第三集但未改变实际首选");
        db.ApplyRouteOrder(plan,ct);
        s.Start();
        var week=db.ReadWeek(1,ct);
        var board=db.ReadWeekReceiving(week,week.Rows,ct);
        var rows=board.Filter("可投递","");
        var selected=rows.Single(r=>r.Show==a);
        Test(rows.Length==2&&selected is {Episode:3,Provider:"原站 FSDM",CanBind:true}&&
            rows.Single(r=>r.Show==b) is {Episode:3,Provider:"xfdmnext",CanBind:false},
            "重启离线队列后周收件采用本季顺序，另一番同号集和模拟权限不变");
        var preview=db.PreviewWeekEnrollment(board,[selected],s.Folder,s.Tail,ct);
        var id=db.EnrollWeek(preview,[a],ct).Single();
        var watch=db.Inbox().Single();
        Test(watch.Id==id&&db.WeekIntakeHistory().Single().Items.Single() is
            {Show:a,Episode:3,Provider:"原站 FSDM",Waiting:true,Bind:true},
            "单集登记凭据保留新来源和模拟授权，不替未选番登记");
        File.Copy(clip,watch.ExpectedPath);
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--db");start.ArgumentList.Add(s.Database);
        using(var child=Process.Start(start)??throw new IOException("无法启动选源离线后台。")){
            try{
                // A cold start on a busy machine may take longer than a single
                // pipe connect timeout. Only the read-only readiness probe can retry.
                using var startup=CancellationTokenSource.CreateLinkedTokenSource(ct);
                startup.CancelAfter(TimeSpan.FromSeconds(25));
                while(true){
                    try{await RuntimePaths.Send(s.Database,"status").WaitAsync(startup.Token);break;}
                    catch(OperationCanceledException)when(!startup.IsCancellationRequested&&!child.HasExited){}
                    catch(TimeoutException)when(!startup.IsCancellationRequested&&!child.HasExited){}
                }
                while(!db.Deliveries().Any(d=>d.State=="回读一致")){
                    if(child.HasExited||db.Inbox().Any(i=>i.Status is "待核实" or "已关闭" or "已失效")||
                        db.RenderJobs().Any(r=>r.State=="failed"))
                        throw new InvalidOperationException("选源后台提前退出或样片未通过："+db.Inbox().Single().Note);
                    await Task.Delay(250,ct);
                }
                await RuntimePaths.Send(s.Database,"shutdown").WaitAsync(ct);
                if(!child.WaitForExit(10000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("选源后台没有正常停机。");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(s.Database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        var receipt=db.WeekIntakeHistory().Single().Items.Single();
        var intake=db.Intakes().Single();
        var desk=db.ReadDesk(a,1).Filter("成片记录").Single();
        Test(receipt.Id==id&&receipt.IntakeId==intake.Id&&receipt.Status=="已交接"&&receipt.Provider==selected.Provider&&
            desk.IntakeId==intake.Id&&desk.Origin==selected.Provider&&desk.Submission=="模拟回读一致"&&
            intake.Digest==inputHash&&MediaEngine.Hash(intake.Local)==inputHash&&MediaEngine.Hash(watch.ExpectedPath)==inputHash,
            "独立后台交接后原登记、来源、收件副本与工作台逐集凭据一致");
        var render=db.RenderJobs().Single();
        var proof=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
        var outputHash=MediaEngine.Hash(render.Output);
        var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        var media=await probe.Probe(render.Output,ct);
        var main=await probe.Probe(clip,ct);
        var ending=await probe.Probe(s.Tail,ct);
        using(var verified=await db.VerifyDeskClip(a,1,3,intake.Id,true,ct)){
            Test(render.Id==intake.RenderId&&proof.SourceHash==inputHash&&proof.TailHash==tailHash&&
                proof.OutputHash==outputHash&&verified.Bytes==new FileInfo(render.Output).Length&&
                media.Audio&&Math.Abs(media.Duration-main.Duration-ending.Duration)<0.4,
                "拼接后复查正片、尾段和成片指纹，音轨、总时长、预览字节一致");
        }
        var delivery=db.Deliveries().Single();
        var attempt=db.Submissions().Single();
        var transfer=db.Transfers().Single();
        var reply=(await new DurableOfflinePlatform(s.Database+".simulated-platform.db")
            .Find(attempt.Account,attempt.Attempt,ct)).Single();
        Test(attempt is {Show:a,Season:1,Episode:3,State:"accepted"}&&attempt.Version==outputHash&&
            delivery.RenderId==render.Id&&delivery.Hash==outputHash&&delivery.Attempt==attempt.Attempt&&
            transfer.RenderId==render.Id&&transfer.Total==new FileInfo(render.Output).Length&&transfer.Percent==100&&
            reply.Code==0&&reply.Aid>0&&reply.Aid==attempt.Aid&&reply.Aid==delivery.Aid&&reply.Bvid==attempt.Bvid,
            "仅所选来源成片一次模拟受理，独立回查版本、双编号及完整传输字节");

        db.ApplyRouteOrder(db.PreviewRouteOrder(s.Report(),[],"",ct),ct);
        using var reopened=new Store(s.Database);
        var row=reopened.ReadDesk(a,1).Rows.Single(r=>r.Episode==3);
        Test(row.Provider=="xfdmnext"&&row.Origin==selected.Provider&&row.Submission=="模拟回读一致"&&
            reopened.WeekIntakeHistory().Single().Items.Single()==receipt&&reopened.Submissions().Single()==attempt&&
            reopened.Control().Intent=="stopped"&&!reopened.Jobs().Any()&&MediaEngine.Hash(clip)==inputHash&&MediaEngine.Hash(s.Tail)==tailHash,
            "恢复全局后重开，当前首选切回简中但既有原站凭据、模拟结果和合成素材不变");
    }
}
