using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class SubWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"分集后台 · "+label);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        var root=Directory.CreateDirectory(Path.Combine(temp,"sub-media-"+Guid.NewGuid().ToString("N"))).FullName;
        await WeekLabAssets.PrepareRenderAsync(root,DateTimeOffset.UtcNow,ffmpeg,ct);
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        File.Copy(Path.Combine(root,"tail","tail.mp4"),s.Tail,true);
        var clip=Path.Combine(root,"input",a+".mp4");
        var excluded=Path.Combine(root,"input",b+".mp4");
        var mainHash=MediaEngine.Hash(clip);
        var excludedHash=MediaEngine.Hash(excluded);
        var tailHash=MediaEngine.Hash(s.Tail);
        WeekReceiving Board(){
            var week=db.ReadWeek(1,ct);
            return db.ReadWeekReceiving(week,week.Rows,ct);
        }
        void Save(string show,string mode,string range){
            var prior=db.ReadSubscription(show,1,ct);
            db.ApplySubscription(db.PreviewSubscription(prior,mode,range,ct),ct);
        }
        Save(a,"只追","3");
        Save(b,"跳过","3");
        s.Start();
        var board=Board();
        var open=board.Filter("可投递","").Single();
        var skipped=board.Rows.Single(r=>r.Show==b&&r.Episode==3);
        Test(open is {Show:a,Episode:3,CanBind:true}&&skipped is {Eligible:false,CanBind:false,Provider:"xfdmnext"}&&
            db.DiscoveryQueue(DateTimeOffset.UtcNow).Single() is {Id:a,Episode:3},
            "两番同号缺集，整周收件与发现队列只放行星港，云帆保留观察线路");

        // Both deliveries exist; a file's presence must not create a subscription.
        var present=Path.Combine(s.Folder,open.FileName);
        var ignored=Path.Combine(s.Folder,skipped.FileName);
        File.Copy(clip,present);
        File.Copy(excluded,ignored);
        bool denied=false;
        try{db.PreviewWeekEnrollment(board,[open,skipped with{Eligible=true}],s.Folder,s.Tail,ct);}
        catch(InvalidOperationException){denied=true;}
        Test(denied&&!db.Inbox().Any()&&!db.WeekIntakeHistory().Any(),
            "投递目录已有两份合成片，篡改云帆的可投递标志仍整批拒绝");
        var preview=db.PreviewWeekEnrollment(board,[open],s.Folder,s.Tail,ct);
        var id=db.EnrollWeek(preview,[a],ct).Single();
        Test(preview.Items.Single().Present&&db.Inbox().Single().ExpectedPath==present&&
            db.WeekIntakeHistory().Single().Items.Single() is {Show:a,Episode:3,Waiting:true,Bind:true},
            "按订阅登记仅接受星港第三集，已到场的未订阅文件不占等待名额");

        var start=new ProcessStartInfo(Path.GetFullPath(worker)){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--db");start.ArgumentList.Add(s.Database);
        using(var child=Process.Start(start)??throw new IOException("无法启动分集订阅离线后台。")){
            try{
                await RuntimePaths.Send(s.Database,"status").WaitAsync(ct);
                while(!db.Deliveries().Any(x=>x.State=="回读一致")){
                    if(child.HasExited||db.Inbox().Any(i=>i.Status is "待核实" or "已关闭" or "已失效")||
                        db.RenderJobs().Any(r=>r.State=="failed"))
                        throw new InvalidOperationException("分集订阅后台未完成交接："+db.Inbox().Single().Note);
                    await Task.Delay(250,ct);
                }
                await RuntimePaths.Send(s.Database,"shutdown").WaitAsync(ct);
                if(!child.WaitForExit(10000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("分集订阅后台未正常停机。");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(s.Database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        var part=db.WeekIntakeHistory().Single().Items.Single();
        var intake=db.Intakes().Single();
        Test(part.Id==id&&part.IntakeId==intake.Id&&part.Status=="已交接"&&part.Provider==open.Provider&&
            intake.Show==a&&intake.Episode==3&&intake.Digest==mainHash&&MediaEngine.Hash(intake.Local)==mainHash&&
            mainHash!=excludedHash&&MediaEngine.Hash(ignored)==excludedHash,
            "独立后台只交接订阅的星港正片，来源和指纹对应，未误用同号云帆素材");
        var render=db.RenderJobs().Single();
        var proof=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
        var output=MediaEngine.Hash(render.Output);
        var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        var result=await probe.Probe(render.Output,ct);
        var main=await probe.Probe(clip,ct);
        var tail=await probe.Probe(s.Tail,ct);
        Test(render.Id==intake.RenderId&&render.State=="completed"&&proof.SourceHash==mainHash&&
            proof.TailHash==tailHash&&proof.OutputHash==output&&result.Audio&&
            Math.Abs(result.Duration-main.Duration-tail.Duration)<0.4,
            "独立后台拼接后核对三份指纹、成片音轨及正片加尾段时长");
        var attempt=db.Submissions().Single();
        var delivery=db.Deliveries().Single();
        var transfer=db.Transfers().Single();
        var reply=(await new DurableOfflinePlatform(s.Database+".simulated-platform.db")
            .Find(attempt.Account,attempt.Attempt,ct)).Single();
        Test(attempt is {Show:a,Season:1,Episode:3,State:"accepted"}&&attempt.Version==output&&
            delivery.RenderId==render.Id&&delivery.Hash==output&&delivery.Attempt==attempt.Attempt&&
            transfer.RenderId==render.Id&&transfer.Total==new FileInfo(render.Output).Length&&transfer.Percent==100&&
            reply.Code==0&&reply.Aid>0&&reply.Aid==attempt.Aid&&reply.Aid==delivery.Aid&&reply.Bvid==attempt.Bvid,
            "订阅成片只产生一次模拟受理，独立回查双编号、版本和全部传输字节");

        Save(a,"跳过","3");
        Save(b,"全季","");
        using(var reopened=new Store(s.Database)){
            var history=reopened.ReadSubscription(a,1,ct).Rows.Single(r=>r.Episode==3);
            var row=reopened.ReadDesk(a,1).Filter("成片记录").Single();
            using var verified=await reopened.VerifyDeskClip(a,1,3,intake.Id,true,ct);
            Test(history is {Included:false,Received:true,CanReceive:false}&&history.Origin==open.Provider&&
                row.Origin==open.Provider&&row.Submission=="模拟回读一致"&&row.IntakeId==intake.Id&&
                verified.Bytes==new FileInfo(render.Output).Length&&reopened.WeekIntakeHistory().Single().Items.Single()==part&&
                reopened.Submissions().Single()==attempt&&reopened.Control().Intent=="stopped",
                "停机跳过已完成的星港第三集，重开仍可核验成片、原收件凭据与模拟回查");
        }
        s.Start();
        try{
            var restored=Board();
            var next=restored.Filter("可投递","").Single();
            Test(next is {Show:b,Episode:3,CanBind:false}&&next.FileName==skipped.FileName&&
                db.PreviewWeekEnrollment(restored,[next],s.Folder,s.Tail,ct).Items.Single().Present&&
                db.DiscoveryQueue(DateTimeOffset.UtcNow).Single() is {Id:b,Episode:3},
                "恢复云帆全季后同一文件可重新预检，不继承星港的模拟投稿授权");
            Test(db.Inbox().Single().Id==id&&db.Intakes().Single().Id==intake.Id&&
                db.RenderJobs().Single().Id==render.Id&&db.Submissions().Single()==attempt&&!db.Jobs().Any()&&
                MediaEngine.Hash(ignored)==excludedHash&&MediaEngine.Hash(present)==mainHash&&
                MediaEngine.Hash(s.Tail)==tailHash&&MediaEngine.Hash(render.Output)==output,
                "恢复订阅不自动登记或重投，两个投递件、尾段和已有成片保持不变");
        }finally{db.Stop();}
    }
}
