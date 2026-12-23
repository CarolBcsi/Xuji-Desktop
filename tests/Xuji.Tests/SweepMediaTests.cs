using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class SweepMediaTests {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,Action<bool,string> check){
        const string show="Sweep38";
        void Test(bool ok,string name)=>check(ok,"联搜投递 · "+name);
        var root=Path.Combine(temp,"sweep-media-"+Guid.NewGuid().ToString("N"));
        string Dir(string leaf)=>Directory.CreateDirectory(Path.Combine(root,leaf)).FullName;
        var metadata=Dir("metadata");
        foreach(var f in Directory.GetFiles(fixture,"*.json"))File.Copy(f,Path.Combine(metadata,Path.GetFileName(f)));
        var drop=Dir("inbox");
        var path=Path.Combine(Dir("queue"),"offline.db");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        async Task<string> Clip(string label,string color,int hz){
            string file=Path.Combine(Dir("synthetic"),label+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
                "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        var clips=new Dictionary<int,string>{
            [3]=await Clip("原站 第3集","red",340),
            [5]=await Clip("备源 第5集","green",610)
        };
        var tail=await Clip("共同尾段","blue",800);
        var hashes=Directory.GetFiles(metadata).Concat(clips.Values).Append(tail).ToDictionary(f=>f,MediaEngine.Hash);
        using var db=new Store(path);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        RouteSandbox.PreferRice(db);
        // The independent trusted catalog is the only basis for receiving a missing episode.
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(metadata,"calendar.json"))));
        db.BindBangumi(show,380001);
        var preview=db.PreviewSweep(show,1,Path.Combine(metadata,"sweep.json"),ct);
        Test(preview.CanApply&&db.ApplySweep(preview,ct)==3&&db.Control().Intent=="stopped",
            "星港名单绑定后联搜三个来源，不启动队列");
        var routes=db.SourceRoutes(show,1).ToDictionary(x=>x.Episode);
        Test(routes.Count==5&&routes[2].Provider=="xfdmnext"&&routes[2].Alternatives==1&&
            routes[3].Source=="FSDM"&&routes[5].Source=="AniCh"&&routes.Values.All(x=>!x.Attachment)&&
            db.MirrorJobs().Length==0&&db.Inbox().Count==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "首选优先，第三集原站、第五集备选；观察结果不冒充附件或投递授权");

        async Task Queue(Func<Process,Task> action){
            var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
            start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new InvalidOperationException("无法启动测试 Worker");
            try{
                await RuntimePaths.Send(path,"status");
                if(db.Control().Intent!="stopped")throw new InvalidOperationException("后台未保持初始停止状态");
                await RuntimePaths.Send(path,"run-queue");
                await action(child);
                await RuntimePaths.Send(path,"shutdown");
                if(!child.WaitForExit(6000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("联搜后台未正常停机");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        bool Denied(params SourceRoute[] selection){
            try{db.WatchSourceInbox(selection,drop,tail,true,db.Control().Generation);return false;}
            catch(InvalidOperationException){return true;}
        }
        await Queue(async child=>{
            var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(g=>g.Episode);
            Test(gaps.Count==2&&gaps[3].Kind=="缺口"&&gaps[5].Kind=="新增"&&db.Jobs().Count==0,
                "可信台账只放行中间缺口与新增集，不采用标签任务");
            Test(Denied(routes[3],routes[2])&&db.Inbox().Count==0,"混入已齐集整批拒绝");
            Test(Denied(routes[3],routes[5] with{Revision="changed"})&&db.Inbox().Count==0,
                "末集来源凭据失效整批回滚，不残留首集投递");
            var ids=db.WatchSourceInbox([routes[3],routes[5]],drop,tail,true,db.Control().Generation);
            var watches=db.Inbox().ToDictionary(x=>x.Gap.Episode);
            Test(ids.SequenceEqual(new[]{watches[3].Id,watches[5].Id})&&watches.Values.All(w=>w.Bind&&
                w.ExpectedPath==Path.Combine(drop,InboxItem.NameFor(gaps[w.Gap.Episode]))&&!File.Exists(w.ExpectedPath)),
                "只登记经确认的两个本机文件名，分别绑定模拟回查");
            foreach(var (n,source) in clips)File.Copy(source,watches[n].ExpectedPath);
            // Never call PollInbox, ProcessIntake, RenderQueueRunner or ProcessDelivery here.
            var clock=Stopwatch.StartNew();
            while(db.Deliveries().Count(d=>d.State=="回读一致")<2){
                if(child.HasExited||clock.Elapsed.TotalSeconds>115||db.Inbox().Any(x=>x.Status is "待核实" or "已关闭"))
                    throw new InvalidOperationException("联搜投递未形成两条回执："+string.Join(" / ",
                        db.Inbox().Select(x=>x.Status+":"+x.Note).Concat(db.Intakes().Select(x=>x.State+":"+x.Error))
                            .Concat(db.RenderJobs().Select(x=>x.State+":"+x.Error)).Concat(db.Deliveries().Select(x=>x.State))));
                await Task.Delay(180,ct);
            }
            var remote=path+".simulated-platform.db";
            if(!File.Exists(remote))throw new InvalidDataException("独立模拟平台库不存在");
            var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
            foreach(var (n,source) in clips){
                var item=db.Inbox().Single(x=>x.Id==watches[n].Id);
                var intake=db.Intakes().Single(x=>x.Id==item.IntakeId);
                var origin=routes[n].Source;
                Test(item.Status=="已交接"&&intake.Episode==n&&intake.FirstSeen==gaps[n].FirstSeen&&
                    intake.Digest==hashes[source]&&MediaEngine.Hash(item.ExpectedPath)==hashes[source]&&
                    MediaEngine.Hash(intake.Local)==hashes[source]&&db.Events().Count(e=>e.Kind=="SHELF_HANDOFF"&&
                        e.Detail==$"{origin} · {show} S1E{n} → #{intake.Id}")==1,
                    $"第 {n} 集 {origin} 来源、首次缺集时间、接收号和文件指纹唯一对应");
                var render=db.RenderJobs().Single(x=>x.Id==intake.RenderId);
                var media=await probe.Probe(render.Output,ct);
                var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
                var digest=MediaEngine.Hash(render.Output);
                Test(render.State=="completed"&&media.Audio&&Math.Abs(media.Duration-2)<0.4&&
                    evidence.SourceHash==hashes[source]&&evidence.TailHash==hashes[tail]&&evidence.OutputHash==digest,
                    $"第 {n} 集真实拼接、音轨、时长、正片和尾段指纹一致");
                var transfer=db.Transfers().Single(x=>x.RenderId==render.Id);
                var delivery=db.Deliveries().Single(x=>x.RenderId==render.Id);
                var submission=db.Submissions().Single(x=>x.Attempt==delivery.Attempt);
                var response=(await new DurableOfflinePlatform(remote).Find(submission.Account,submission.Attempt,ct)).Single();
                Test(transfer.Percent==100&&transfer.Total==new FileInfo(render.Output).Length&&
                    delivery.State=="回读一致"&&delivery.Episode==n&&delivery.Hash==digest&&submission.Version==digest&&
                    submission is {State:"accepted",Show:show,Season:1}&&submission.Episode==n&&
                    response.Code==0&&response.Aid>0&&response.Aid==submission.Aid&&response.Bvid==submission.Bvid&&delivery.Aid==response.Aid,
                    $"第 {n} 集模拟平台独立回读唯一受理双编号，字节与所选成片一致");
            }
        });
        var receipts=db.Submissions().OrderBy(s=>s.Episode).ToArray();
        await Queue(async child=>{
            using var reopened=new Store(path);
            await Task.Delay(2800,ct);
            Test(!child.HasExited&&Denied(routes[3],routes[5])&&reopened.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0&&
                reopened.Inbox().Count==2&&reopened.Intakes().Count==2&&reopened.RenderJobs().Count==2&&
                reopened.Transfers().Count==2&&reopened.Deliveries().Count==2&&receipts.Length==2&&
                receipts.Select(s=>s.Version).Distinct().Count()==2&&receipts.Select(s=>s.Aid).Distinct().Count()==2&&
                reopened.Submissions().OrderBy(s=>s.Episode).SequenceEqual(receipts)&&
                receipts.All(s=>reopened.SubmissionTrace(s).Steps.Count(x=>x.Stage=="准备提交")==1),
                "重启独立后台拒绝重复登记，每集恰有一次提交、回执和出片");
        });
        Test(db.Control().Intent=="stopped"&&hashes.All(x=>MediaEngine.Hash(x.Key)==x.Value),
            "后台正常停机，联搜夹具、合成正片与尾段保持原样");
    }
}
