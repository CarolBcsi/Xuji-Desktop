using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class BatchWorkerTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check,string? examples=null){
        void Test(bool ok,string label)=>check(ok,"批量镜像独立 Worker · "+label);
        const string show="Batch36";
        var root=Directory.CreateDirectory(Path.Combine(temp,"batch-worker-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"queue")).FullName,"offline.db");
        var media=Directory.CreateDirectory(Path.Combine(root,"fixture")).FullName;
        var manifest=Path.Combine(media,"两条授权来源.json");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        async Task<string> Clip(string name,string color,int hz){
            string file=Path.Combine(media,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
                "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        var primary=await Clip(show+"-S01E03-FSDM","red",330);
        var alternate=await Clip(show+"-S01E03-AniCh","yellow",440);
        var fallback=await Clip(show+"-S01E05-AniCh","green",550);
        var tail=await Clip("片尾","blue",660);
        var first=await BatchAuthor.Prepare(show,1,"FSDM",[primary],ct);
        var second=await BatchAuthor.Prepare(show,1,"AniCh",[alternate,fallback],ct);
        // Invert manifest order: only the user's provider order may decide which copy of E03 wins.
        BatchManifest.SaveNew(manifest,new(show,1,[..second.Files,..first.Files]));
        var originals=new[]{primary,alternate,fallback,tail,manifest}.ToDictionary(x=>x,MediaEngine.Hash);
        Test(originals.Values.Distinct().Count()==5&&BatchManifest.Read(manifest,ct).Files.Length==3,
            "生成两源三份不同样片与独立片尾，清单中原站缺第 5 集");

        using var db=new Store(path);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        if(examples!=null){
            var scan=new LocalCatalog().Load(examples,false,ct);
            Test(scan.Site=="FSDM"&&scan.Captured.Year==2000&&scan.Entries.Single() is {Id:show,Title:"星河",Season:1,Status:"ok"},
                "演练目录与详情一致，时间刻意过期，仅在隔离内存副本设置演练时间");
            db.RecordScan(scan with{Captured=now},now);
        }else{
            var detail=new SiteDetail(show,"星河",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
            db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        }
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        if(examples==null){
            db.ImportSourcePage("FSDM",show,1,"""[{"title":"星河","link":"https://fixture.invalid/watch/36"}]""");
            db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":36,"title":"星河"}]}""");
        }else{
            foreach(var source in new[]{"FSDM","AniCh"})
                db.ImportSourcePage(source,show,1,File.ReadAllText(Path.Combine(examples,source.ToLowerInvariant()+"-search.json")));
        }
        foreach(var candidate in db.SourceCandidates(show,1))db.BindSource(candidate,true);
        foreach(var hit in db.SourceCandidates(show,1)){
            // Synthetic enclosure identifiers only. No test path may dereference these URLs.
            var report=db.ImportSourceEpisodes(hit,examples!=null?File.ReadAllText(Path.Combine(examples,hit.Source.ToLowerInvariant()+"-rss.xml")):$"""
                <rss version="2.0"><channel><title>星河</title>
                  <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/3.mp4"/></item>
                  <item><title>第5话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/5.mp4"/></item>
                </channel></rss>
                """,true);
            if(report.Status!="ok"||report.Added!=2)throw new InvalidDataException("测试附件快照不完整："+report.Reason);
        }
        var options=db.SourceOptions(show,1);
        Test(options.Length==4&&options.All(x=>x.Attachment)&&
            new[]{3,5}.All(n=>options.Where(x=>x.Episode==n).Select(x=>x.Source).SequenceEqual(["FSDM","AniCh"]))&&
            db.SourceRoutes(show,1).All(x=>x.Source=="FSDM")&&db.BatchHistoryRows().Length==0,
            "两集均有两份独立授权 RSS 记录，观察排序仍为原站优先，尚无批次");

        async Task WithWorker(Func<Process,Task> action){
            var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
            start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new InvalidOperationException("无法启动测试 Worker");
            try{
                await RuntimePaths.Send(path,"status");
                if(db.Control().Intent!="stopped")throw new InvalidOperationException("后台启动后未保持停止");
                await RuntimePaths.Send(path,"run-queue");
                await action(child);
                await RuntimePaths.Send(path,"shutdown");
                if(!child.WaitForExit(6000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("隔离 Worker 未正常停止");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        await WithWorker(async child=>{
            var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow);
            Test(gaps.Count==2&&gaps.Any(g=>g.Episode==3&&g.Kind=="缺口")&&gaps.Any(g=>g.Episode==5&&g.Kind=="新增"),
                "可信目录中 1、2、4 已齐，只接收中间缺口 3 与新增 5");
            var plan=await db.PreviewBatch(show,1,[3,5],false,manifest,tail,ct);
            var selected=plan.Lines.ToDictionary(x=>x.Offer.Gap.Episode);
            Test(selected.Count==2&&selected[3].Offer.Route.Source=="FSDM"&&selected[3].Offer.Digest==originals[primary]&&
                selected[5].Offer.Route.Source=="AniCh"&&selected[5].Offer.Digest==originals[fallback]&&
                !string.IsNullOrWhiteSpace(selected[5].Reason)&&db.MirrorJobs().Length==0&&db.Intakes().Count==0&&db.Jobs().Count==0,
                "预检依来源顺序选择第 3 集，原站清单缺项时第 5 集选备源，未生成任务");
            var id=db.QueueBatch(plan,true);
            // Only the separate Worker may run transfers, FFmpeg, simulated submissions and readbacks.
            var clock=Stopwatch.StartNew();
            while(db.Deliveries().Count(x=>x.State=="回读一致")<2){
                var rows=db.MirrorJobs();
                if(child.HasExited||clock.Elapsed>TimeSpan.FromSeconds(115)||rows.Any(x=>x.State is "待复核" or "已失效" or "已撤销"))
                    throw new InvalidOperationException("批量镜像未形成两条完整回执："+string.Join(" / ",
                        rows.Select(x=>x.Offer.Gap.Episode+":"+x.State+":"+x.Note)
                        .Concat(db.Intakes().Select(x=>x.State+":"+x.Error))
                        .Concat(db.RenderJobs().Select(x=>x.State+":"+x.Error))
                        .Concat(db.Deliveries().Select(x=>x.State))));
                await Task.Delay(150,ct);
            }
            var batch=db.BatchHistoryRows().Single();
            Test(batch.Id==id&&batch.Show==show&&batch.Season==1&&batch.Bind&&!batch.Full&&batch.Jobs.Length==2&&
                batch.Jobs.Select(x=>x.IntakeId).Distinct().Count()==2&&db.Inbox().Count==0&&db.CancelBatch(id)==0,
                "一批两次唯一交接，不创建投递箱条目，已交接不能整批反撤");
            Test(db.Intakes().OrderBy(x=>x.Id).Select(x=>x.Episode).SequenceEqual([5,3]),
                "正常自动按新增优先于缺口领取，不受清单或点选顺序影响");
            var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
            var remote=path+".simulated-platform.db";
            if(!File.Exists(remote))throw new InvalidDataException("缺少独立模拟平台库");
            foreach(var n in new[]{3,5}){
                var job=batch.Jobs.Single(x=>x.Offer.Gap.Episode==n);
                var offer=selected[n].Offer;
                var intake=db.Intakes().Single(x=>x.Id==job.IntakeId);
                Test(job.State=="已交接"&&job.Bind&&job.Offer==offer&&job.Received==offer.Bytes&&
                    intake is {Site:"FSDM",Show:show,Season:1,Bind:true}&&intake.Episode==n&&intake.FirstSeen==offer.Gap.FirstSeen&&
                    intake.Digest==offer.Digest&&intake.Source!=offer.File&&intake.Local!=intake.Source&&
                    MediaEngine.Hash(intake.Source)==offer.Digest&&MediaEngine.Hash(intake.Local)==offer.Digest,
                    $"第 {n} 集 {offer.Route.Source} 传输与收件分别落盘，首见、字节、摘要与预检一致");
                var render=db.RenderJobs().Single(x=>x.Id==intake.RenderId);
                var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
                var output=await probe.Probe(render.Output,ct);
                var digest=MediaEngine.Hash(render.Output);
                Test(render.State=="completed"&&output.Audio&&Math.Abs(output.Duration-2)<0.4&&
                    evidence.SourceHash==offer.Digest&&evidence.TailHash==originals[tail]&&evidence.OutputHash==digest,
                    $"第 {n} 集真实 FFmpeg 拼接并独立核对时长、音轨、正片和片尾及输出摘要");
                var transfer=db.Transfers().Single(x=>x.RenderId==render.Id);
                var delivery=db.Deliveries().Single(x=>x.RenderId==render.Id);
                var receipt=db.Submissions().Single(x=>x.Attempt==delivery.Attempt);
                var match=(await new DurableOfflinePlatform(remote).Find(receipt.Account,receipt.Attempt,ct)).Single();
                Test(transfer.Percent==100&&transfer.Total==new FileInfo(render.Output).Length&&delivery.Episode==n&&
                    delivery.State=="回读一致"&&delivery.Hash==digest&&receipt.Version==digest&&
                    receipt is {Show:show,Season:1,State:"accepted"}&&receipt.Episode==n&&
                    match.Code==0&&match.Aid>0&&match.Aid==receipt.Aid&&match.Bvid==receipt.Bvid&&delivery.Aid==receipt.Aid,
                    $"第 {n} 集成片传输量、版本与独立模拟平台单次受理双编号回读一致");
            }
        });
        var saved=db.BatchHistoryRows().Single();
        var receipts=db.Submissions().OrderBy(x=>x.Episode).ToArray();
        Test(receipts.Length==2&&receipts.Select(x=>x.Aid).Distinct().Count()==2&&receipts.Select(x=>x.Version).Distinct().Count()==2,
            "两个独立模拟受理编号分别绑定不同成片");
        await WithWorker(async child=>{
            using var reopened=new Store(path);
            await Task.Delay(2600,ct);
            var current=reopened.BatchHistoryRows().Single();
            Test(!child.HasExited&&current.Id==saved.Id&&current.Jobs.OrderBy(x=>x.Id).SequenceEqual(saved.Jobs.OrderBy(x=>x.Id))&&
                reopened.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0&&reopened.MirrorJobs().Length==2&&
                reopened.Intakes().Count==2&&reopened.RenderJobs().Count==2&&reopened.Transfers().Count==2&&
                reopened.Deliveries().Count==2&&reopened.Submissions().OrderBy(x=>x.Episode).SequenceEqual(receipts)&&
                receipts.All(s=>reopened.SubmissionTrace(s).Steps.Count(x=>x.Stage=="准备提交")==1),
                "重启独立后台再开队列，唯一批次、两条业务链及各自发送边界不增加");
        });
        Test(db.Control().Intent=="stopped"&&originals.All(pair=>MediaEngine.Hash(pair.Key)==pair.Value),
            "后台正常退出，未采用的备份样片、双源输入、片尾与清单原样保留");
    }
}
