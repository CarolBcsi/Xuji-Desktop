using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class MirrorWorkerTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"离线附件独立 Worker · "+label);
        const string show="Mirror35";
        var root=Directory.CreateDirectory(Path.Combine(temp,"mirror-"+Guid.NewGuid().ToString("N"))).FullName;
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
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":35,"title":"星港"}]}""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var hit=db.SourceCandidates(show,1).Single();
        // This fixture is explicitly paired by the operator, NOT an AniCh playback or download service.
        var report=db.ImportSourceEpisodes(hit,"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第2话</title><enclosure type="video/mp4" url="https://fixture.invalid/2.mp4"/></item>
              <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/3.mp4"/></item>
            </channel></rss>
            """,true);
        var route=db.SourceRoutes(show,1).Single(x=>x.Episode==3);
        Test(hit.Link=="AniCh-35"&&hit.Bound&&report.Status=="ok"&&report.Added==2&&
            route is {Source:"AniCh",Attachment:true}&&db.MirrorJobs().Length==0,
            "解码搜索命中与另行授权的本地 RSS 配对，两集观察未触发传输");
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new InvalidOperationException("离线 Worker 未启动");
        try{
            await RuntimePaths.Send(path,"status");
            Test(db.Control().Intent=="stopped","启动保持停止");
            await RuntimePaths.Send(path,"run-queue");
            var gap=db.DiscoveryQueue(DateTimeOffset.UtcNow).Single();
            var offer=await db.PreviewMirror(route,source,tail,ct);
            Test(gap is {Site:"FSDM",Id:show,Season:1,Episode:3}&&offer.Gap==gap&&offer.Route==route&&
                offer.Ticket==db.CheckArrival(gap)&&offer.Generation==db.Control().Generation&&
                offer.Bytes==bytes&&offer.Digest==digest&&offer.TailDigest==ending&&
                db.Intakes().Count==0&&db.Jobs().Count==0&&db.MirrorJobs().Length==0,
                "原站唯一缺集与备选源附件跨源核准，锁定代次、正片和尾段，不创建演练任务");
            var id=db.QueueMirror(offer,true);
            // From here only the child process may do the transfer, handoff, edit, submission and readback.
            var clock=Stopwatch.StartNew();
            while(!db.Deliveries().Any(d=>d.State=="回读一致")){
                var task=db.MirrorJobs().Single();
                if(child.HasExited||clock.Elapsed>TimeSpan.FromSeconds(75)||task.State is "待复核" or "已撤销" or "已失效")
                    throw new InvalidOperationException("镜像闭环未完成："+task.State+":"+task.Note+" / "+
                        string.Join(" / ",db.Intakes().Select(x=>x.State+":"+x.Error)
                            .Concat(db.RenderJobs().Select(x=>x.State+":"+x.Error))
                            .Concat(db.Deliveries().Select(x=>x.State))));
                await Task.Delay(150,ct);
            }
            var mirror=db.MirrorJobs().Single();
            var intake=db.Intakes().Single();
            Test(mirror.Id==id&&mirror.Offer==offer&&mirror.Bind&&mirror.State=="已交接"&&
                mirror.Received==bytes&&mirror.IntakeId==intake.Id&&db.Inbox().Count==0&&
                intake is {Site:"FSDM",Show:show,Season:1,Episode:3,Bind:true}&&intake.FirstSeen==gap.FirstSeen,
                "唯一镜像交接至可信缺集，传输字节及首次发现时间一致，不绕道投递箱");
            Test(intake.Source!=source&&intake.Source!=intake.Local&&intake.Digest==digest&&intake.TailHash==ending&&
                MediaEngine.Hash(intake.Source)==digest&&MediaEngine.Hash(intake.Local)==digest,
                "镜像落盘及离线收件副本与输入逐份核对 SHA-256");
            using(var read=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly}.ToString())){
                read.Open();
                using var q=read.CreateCommand();
                q.CommandText="SELECT route FROM shelf_receipt WHERE intake=$id";
                q.Parameters.AddWithValue("$id",intake.Id);
                Test(q.ExecuteScalar() is string json&&JsonSerializer.Deserialize<SourceRoute>(json)==route,
                    "入库来源凭据保留备选源、分集与版本");
                q.CommandText="SELECT count(*) FROM feed_receipt WHERE episode_key LIKE 'mirror-%' AND digest=$hash AND bytes=$bytes";
                q.Parameters.Clear();
                q.Parameters.AddWithValue("$hash",digest);
                q.Parameters.AddWithValue("$bytes",bytes);
                Test(Convert.ToInt64(q.ExecuteScalar())==1,"持久传输凭据有镜像专用键、字节和哈希");
            }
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
            await RuntimePaths.Send(path,"stop");
            await RuntimePaths.Send(path,"run-queue");
            bool refused=false;
            try{db.QueueMirror(offer,true);}catch(InvalidOperationException){refused=true;}
            Test(refused&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0,"停止再开，旧授权不能重复接收已受理集");
            await RuntimePaths.Send(path,"shutdown");
            Test(child.WaitForExit(6000)&&child.ExitCode==0&&db.Control().Intent=="stopped","后台退出且持久停止");
            using var fresh=new Store(path);
            Test(fresh.MirrorJobs().Single()==mirror&&fresh.Intakes().Count==1&&fresh.RenderJobs().Count==1&&
                fresh.Submissions().Single()==receipt&&fresh.Deliveries().Single()==delivery&&
                fresh.SubmissionTrace(receipt).Steps.Count(s=>s.Stage=="准备提交")==1&&
                MediaEngine.Hash(source)==digest&&MediaEngine.Hash(tail)==ending,
                "重开保留镜像凭据及唯一发送边界，两份合成输入不变");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
            }
        }
    }
}
