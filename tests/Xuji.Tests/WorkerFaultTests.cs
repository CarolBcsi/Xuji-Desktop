using System.Diagnostics;
using System.Text.Json;

using Xuji.Core;

public static class WorkerFaultTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"后台异常恢复 · "+label);
        const string show="Fault37";
        var root=Directory.CreateDirectory(Path.Combine(temp,"fault-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"queue")).FullName,"offline.db");
        var media=Directory.CreateDirectory(Path.Combine(root,"fixture")).FullName;
        var source=Path.Combine(media,"星港 第3集.mp4");
        var tail=Path.Combine(media,"片尾.mp4");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        async Task Make(string file,string color,int hz)=>await MediaEngine.Run(ffmpeg,
            ["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
             "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
             "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
        await Make(source,"red",420);
        await Make(tail,"blue",840);
        var digest=MediaEngine.Hash(source);
        var ending=MediaEngine.Hash(tail);
        var bytes=new FileInfo(source).Length;
        using var db=new Store(path);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":37,"title":"星港"}]}""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var hit=db.SourceCandidates(show,1).Single();
        // This fixture is explicitly paired by the operator, NOT an AniCh playback or download service.
        db.ImportSourceEpisodes(hit,"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第2话</title><enclosure type="video/mp4" url="https://fixture.invalid/2.mp4"/></item>
              <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/3.mp4"/></item>
            </channel></rss>
            """,true);
        var route=db.SourceRoutes(show,1).Single(x=>x.Episode==3);
        worker=Path.GetFullPath(worker);
        if(!string.Equals(Path.GetFileName(worker),"Xuji.Worker.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("独立故障测试只允许使用 Xuji.Worker.exe");
        RecoveryDecision Tick()=>db.SuperviseWorker(worker,true,ct);
        async Task Until(Func<bool> done,string label,int seconds=15){
            var clock=Stopwatch.StartNew();
            while(!done()){
                if(clock.Elapsed.TotalSeconds>seconds)throw new TimeoutException(label);
                await Task.Delay(150,ct);
            }
        }
        var start=new ProcessStartInfo(worker){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new InvalidOperationException("离线 Worker 未启动");
        bool launched=false,clean=false;
        try{
            await RuntimePaths.Send(path,"status");
            await RuntimePaths.Send(path,"run-queue");
            var offer=await db.PreviewMirror(route,source,tail,ct);
            MirrorJob pending;
            WorkerBeat original;
            // An ordinary sharing violation creates a durable retry. Do not change the DB clock or deadlines.
            using(var held=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.None)){
                var id=db.QueueMirror(offer,true);
                await Until(()=>db.MirrorJobs().Single().State=="退避"&&db.ReadWorkerBeat()!=null,"等待后台实际接单、共享冲突和心跳");
                pending=db.MirrorJobs().Single();
                original=db.ReadWorkerBeat()!;
                Test(pending is {State:"退避",Failures:1,Retry:not null,IntakeId:0}&&pending.Id==id&&
                     pending.Offer==offer&&db.Intakes().Count==0&&db.Jobs().Count==0,
                     "真实独占锁令已领取的业务任务持久退避，无演练任务");
                // Fail closed; only terminate the exact Process handle we created for this unique test database.
                if(child.HasExited||original.Owner.Pid!=child.Id||original.Owner.StartTicks!=child.StartTime.ToUniversalTime().Ticks||
                    WorkerIdentity.Find(child.Id)!=original.Owner||!worker.Equals(original.Owner.Executable,StringComparison.OrdinalIgnoreCase)||
                    original.Generation!=offer.Generation||Tick().State!="running")
                    throw new InvalidOperationException("原后台身份、代次或心跳不匹配，拒绝故障注入");
                child.Kill();
                if(!child.WaitForExit(6000)||child.ExitCode==0)throw new InvalidOperationException("未观察到测试子进程异常退出");
            }
            var finalBeat=db.ReadWorkerBeat()!;
            Test(finalBeat.Owner==original.Owner&&Tick().State=="grace"&&db.Control()==("simulation",offer.Generation),
                "子进程异常退出后仍保持运行意图，进入心跳宽限期");
            RecoveryDecision decision;
            do{
                await Task.Delay(150,ct);
                decision=Tick();
            }while(decision.State is "grace" or "busy");
            var scheduled=db.ReadWorkerBeat()!;
            Test(decision is {State:"schedule",DelaySeconds:3}&&scheduled.Due>=finalBeat.Stamp+13_000&&
                scheduled.Attempts==0&&Tick().State=="waiting","实等十秒心跳宽限，首轮三秒退避持久化且不会抢跑");
            do{
                await Task.Delay(150,ct);
                decision=Tick();
            }while(decision.State=="waiting");
            launched=decision.State=="launch";
            if(!launched)throw new InvalidOperationException("未触发自动恢复："+decision.Message);
            await Until(()=>db.ReadWorkerBeat() is {} b&&b.Owner!=original.Owner,"等待自动恢复的后台首个心跳");
            var next=db.ReadWorkerBeat()!;
            Test(next.Owner.Pid!=original.Owner.Pid&&WorkerIdentity.Find(next.Owner.Pid)==next.Owner&&
                next.Fingerprint==original.Fingerprint&&next.Generation==offer.Generation&&next.Attempts==1&&
                next.Ticket==""&&next.Due==0&&next.Stamp>=scheduled.Due&&Tick().State=="running",
                "实等退避到期后自动接回，同版本同代次、新身份、一次性凭据已消费");
            Test(db.MirrorJobs().Single()==pending&&db.Submissions().Count==0,
                "重启保留同一任务、授权摘要、失败次数及原重试期限，未抢先投稿");
            await Until(()=>db.Deliveries().Any(d=>d.State=="回读一致"),"等待后台自行到期重试、剪辑和模拟回查",75);
            var mirror=db.MirrorJobs().Single();
            var intake=db.Intakes().Single();
            Test(DateTimeOffset.UtcNow>=pending.Retry&&mirror.Id==pending.Id&&mirror.Offer==offer&&
                mirror.State=="已交接"&&mirror.Received==bytes&&mirror.IntakeId==intake.Id&&
                intake.Digest==digest&&intake.TailHash==ending&&MediaEngine.Hash(intake.Local)==digest,
                "原任务到期自行重试并交接唯一收件，核对字节与摘要");
            var render=db.RenderJobs().Single();
            var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
            var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
            var output=await probe.Probe(render.Output,ct);
            var hash=MediaEngine.Hash(render.Output);
            Test(render.Id==intake.RenderId&&render.State=="completed"&&output.Audio&&Math.Abs(output.Duration-2)<0.4&&
                evidence.SourceHash==digest&&evidence.TailHash==ending&&evidence.OutputHash==hash,
                "真实 FFmpeg 拼接后独立探测时长、音轨及三份摘要");
            var transfer=db.Transfers().Single();
            var delivery=db.Deliveries().Single();
            var receipt=db.Submissions().Single();
            Test(transfer.RenderId==render.Id&&transfer.Percent==100&&transfer.Total==new FileInfo(render.Output).Length&&
                delivery.RenderId==render.Id&&delivery.Hash==hash&&receipt.Version==hash&&
                receipt is {Show:show,Season:1,Episode:3,State:"accepted"}&&delivery.Attempt==receipt.Attempt,
                "模拟投稿字节、成片版本和唯一受理尝试一致");
            var remote=path+".simulated-platform.db";
            if(!File.Exists(remote))throw new InvalidDataException("缺少独立模拟平台账本");
            var other=(await new DurableOfflinePlatform(remote).Find(receipt.Account,receipt.Attempt,ct)).Single();
            Test(other.Code==0&&other.Aid>0&&other.Aid==receipt.Aid&&other.Bvid==receipt.Bvid&&
                delivery.Aid==receipt.Aid&&delivery.State=="回读一致","独立模拟平台按尝试回查双编号，不是线上受理");
            await RuntimePaths.Send(path,"shutdown");
            await Until(()=>WorkerIdentity.Find(next.Owner.Pid)!=next.Owner,"等待接管后台退出");
            clean=true;
            using var fresh=new Store(path);
            var events=fresh.Events();
            Test(new[]{"WORKER_RECOVERY_WAIT","WORKER_RECOVERY_ATTEMPT","WORKER_RECOVERED"}.All(kind=>events.Count(x=>x.Kind==kind)==1)&&
                fresh.Submissions().Single()==receipt&&fresh.SubmissionTrace(receipt).Steps.Count(s=>s.Stage=="准备提交")==1&&
                fresh.Deliveries().Single()==delivery&&MediaEngine.Hash(source)==digest&&MediaEngine.Hash(tail)==ending,
                "重开核对唯一恢复链、唯一发送边界及受理回执，两份合成输入未改动");
            Test(fresh.Control().Intent=="stopped"&&fresh.SuperviseWorker(worker,true).State=="stopped"&&
                Tick().State=="stopped"&&fresh.ReadWorkerBeat()!.Attempts==1,"显式停机后新旧连接均不重新拉起后台");
        }finally{
            if(!clean){
                db.Stop();
                if(!child.HasExited||launched){
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                }
            }
        }
    }
}
