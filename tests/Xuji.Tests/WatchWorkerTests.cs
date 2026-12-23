using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class WatchWorkerTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"多源独立 Worker · "+label);
        const string show="Orbit41",line="简中";
        var root=Directory.CreateDirectory(Path.Combine(temp,"watch-"+Guid.NewGuid().ToString("N"))).FullName;
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        var path=Path.Combine(Folder("queue"),"offline.db");
        var drop=Folder("incoming");
        var source=Path.Combine(Folder("inputs"),"星港 第3集.mp4");
        var tail=Path.Combine(Folder("inputs"),"片尾.mp4");
        var pack=Path.Combine(Folder("schedule"),"episodes.json");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        async Task Make(string file,string color,int hz)=>await MediaEngine.Run(ffmpeg,
            ["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
             "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
             "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
        await Make(source,"red",430);
        await Make(tail,"blue",900);
        var sourceHash=MediaEngine.Hash(source);
        var tailHash=MediaEngine.Hash(tail);
        File.WriteAllText(pack,"""
            {"source":"AniCh","work":"https://example.invalid/detail/41","title":"星港","season":1,
             "lines":[{"name":"繁中","episodes":[12]},{"name":"简中","episodes":[13]}]}
            """);
        using var db=new Store(path);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.ImportSourcePage("AniCh",show,1,"""[{"title":"星港","link":"https://example.invalid/detail/41"}]""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var hit=db.SourceCandidates(show,1).Single();
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new InvalidOperationException("Worker 未启动");
        async Task Until(string phase,Func<bool> ready){
            var clock=Stopwatch.StartNew();
            while(!child.HasExited&&clock.Elapsed<TimeSpan.FromSeconds(60)){
                ct.ThrowIfCancellationRequested();
                if(ready())return;
                await Task.Delay(160,ct);
            }
            throw new TimeoutException(phase+" 未完成："+string.Join(" / ",
                db.ShelfSchedules().Select(x=>x.State+":"+x.Note)
                  .Concat(db.Inbox().Select(x=>x.Status+":"+x.Note))
                  .Concat(db.Intakes().Select(x=>x.State+":"+x.Error))
                  .Concat(db.RenderJobs().Select(x=>x.State+":"+x.Error))
                  .Concat(db.Deliveries().Select(x=>x.State))));
        }
        try{
            await RuntimePaths.Send(path,"status");
            Test(db.Control().Intent=="stopped"&&!db.SourceRoutes(show,1).Any(),"启动保持停止，没有预置分集");
            await RuntimePaths.Send(path,"run-queue");
            var generation=db.Control().Generation;
            var gap=db.DiscoveryQueue(DateTimeOffset.UtcNow).Single();
            Test(gap is {Site:"FSDM",Id:show,Season:1,Episode:3}&&db.Jobs().Count==0,"仅可信原站缺集，无标签演练任务");
            var preview=db.PreviewPack(hit,pack,line,-10);
            var plan=db.ArmShelf(hit,pack,line,-10,0,0,0,generation,Store.PackDigest(preview));
            // Do not call PollShelf, PollInbox, ProcessIntake, RenderQueueRunner or ProcessDelivery here.
            await Until("当日计划",()=>db.ShelfSchedules().Any(s=>s.Id==plan&&s.Last!=null));
            var route=db.SourceRoutes(show,1).Single();
            Test(route is {Source:"AniCh",Original:13,Episode:3,Line:line,Attachment:false}&&
                db.Intakes().Count==0&&db.Submissions().Count==0,"每日计划选择指定线路，13→3，观察不自动收件");
            var watch=db.WatchSourceInbox([route],drop,tail,true,generation).Single();
            var dest=Path.Combine(drop,InboxItem.NameFor(gap));
            var item=db.Inbox().Single();
            Test(item.Id==watch&&item.Bind&&item.ExpectedPath==dest&&!File.Exists(dest),"授权只接受已映射本地集号，保留模拟绑定选择");
            File.Copy(source,dest);
            await Until("合成样片出片和独立模拟回查",()=>db.Deliveries().Any(d=>d.State=="回读一致"));
            var intake=db.Intakes().Single();
            var render=db.RenderJobs().Single();
            var receipt=db.Submissions().Single();
            var delivery=db.Deliveries().Single();
            Test(db.Inbox().Single() is {Status:"已交接"} done&&done.IntakeId==intake.Id&&
                intake.Episode==3&&intake.FirstSeen==gap.FirstSeen&&intake.RenderId==render.Id&&
                render.State=="completed"&&MediaEngine.Hash(intake.Local)==sourceHash,"收件与真实出片同一任务链，保留首次缺集时间");
            var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
            var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
            var output=await probe.Probe(render.Output,ct);
            var hash=MediaEngine.Hash(render.Output);
            Test(output.Audio&&Math.Abs(output.Duration-2)<0.4&&evidence.SourceHash==sourceHash&&
                evidence.TailHash==tailHash&&evidence.OutputHash==hash,"实际 MP4 时长、音轨与输入输出指纹一致");
            var transfer=db.Transfers().Single();
            Test(transfer.RenderId==render.Id&&transfer.Percent==100&&transfer.Total==new FileInfo(render.Output).Length&&
                delivery.RenderId==render.Id&&delivery.Hash==hash&&receipt.Version==hash&&
                receipt is {Show:show,Season:1,Episode:3,State:"accepted"}&&delivery.Attempt==receipt.Attempt,
                "模拟传输字节、成片摘要与唯一受理尝试一致");
            var remote=path+".simulated-platform.db";
            if(!File.Exists(remote))throw new InvalidDataException("缺少独立模拟平台账本");
            var other=(await new DurableOfflinePlatform(remote).Find(receipt.Account,receipt.Attempt,ct)).Single();
            Test(other.Code==0&&other.Aid>0&&other.Aid==receipt.Aid&&other.Bvid==receipt.Bvid&&
                delivery.Aid==receipt.Aid&&delivery.State=="回读一致","独立模拟平台按尝试回读双编号，非线上受理");
            await RuntimePaths.Send(path,"stop");
            await RuntimePaths.Send(path,"run-queue");
            bool refused=false;
            try{db.WatchSourceInbox([route],drop,tail,true,db.Control().Generation);}
            catch(InvalidOperationException){refused=true;}
            Test(refused&&db.ShelfSchedules().Single().State=="已失效"&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0,
                "停止再开后原计划失效，已有受理不能再次登记收件");
            await RuntimePaths.Send(path,"shutdown");
            Test(child.WaitForExit(6000)&&child.ExitCode==0&&db.Control().Intent=="stopped","后台进程实际退出且持久停止");
            using var fresh=new Store(path);
            Test(fresh.Inbox().Count==1&&fresh.Intakes().Count==1&&fresh.RenderJobs().Count==1&&
                fresh.Submissions().Single()==receipt&&fresh.Deliveries().Single()==delivery&&
                fresh.SubmissionTrace(receipt).Steps.Count(x=>x.Stage=="准备提交")==1&&
                MediaEngine.Hash(dest)==sourceHash&&MediaEngine.Hash(tail)==tailHash,
                "重开仅一条发送边界、一份回执，合成输入未改动");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
            }
        }
    }
}
