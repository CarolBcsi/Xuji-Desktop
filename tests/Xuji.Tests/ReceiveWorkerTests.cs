using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class ReceiveWorkerTests {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"周收件后台 · "+label);
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var path=s.Database;
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        var clips=Directory.CreateDirectory(Path.Combine(temp,"week-video-"+Guid.NewGuid().ToString("N"))).FullName;
        async Task<string> Clip(string name,string color,int hz){
            var file=Path.Combine(clips,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
                "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        async Task Host(Func<Process,Task> run){
            var start=new ProcessStartInfo(Path.GetFullPath(worker)){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new InvalidOperationException("无法启动周收件后台");
            try{
                await RuntimePaths.Send(path,"status");
                await run(child);
                await RuntimePaths.Send(path,"shutdown");
                if(!child.WaitForExit(8000)||child.ExitCode!=0||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("周收件后台未正常停机");
            }finally{
                if(!child.HasExited){
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        async Task Until(Process child,Func<bool> done){
            var clock=Stopwatch.StartNew();
            while(!done()){
                if(child.HasExited||clock.Elapsed.TotalSeconds>110||db.Inbox().Any(x=>x.Status is "待核实" or "已关闭"))
                    throw new InvalidOperationException("周收件未完成："+string.Join("；",db.Inbox().Select(x=>$"{x.Gap.Id} {x.Status} {x.Note}")));
                await Task.Delay(250,ct);
            }
        }

        var files=new Dictionary<string,string>{[a]=await Clip(a,"red",340),[b]=await Clip(b,"green",610)};
        File.Copy(await Clip("ending","blue",800),s.Tail,true);
        var hashes=files.ToDictionary(x=>x.Key,x=>MediaEngine.Hash(x.Value));
        var tailHash=MediaEngine.Hash(s.Tail);
        var preview=s.Preview();
        var ids=db.EnrollWeek(preview,[a],ct);
        var watches=db.Inbox().ToDictionary(x=>x.Gap.Id);
        var initial=db.WeekIntakeHistory().Single();
        Test(preview.Items.Length==2&&preview.Items.All(x=>!x.Present)&&initial is {Pending:2,Handed:0,Bound:1,Shows:2}&&
            initial.Items.Select(x=>x.Id).SequenceEqual(ids)&&initial.Items.All(x=>x.Bind==(x.Show==a))&&
            watches[a].ExpectedPath!=watches[b].ExpectedPath,"一次确认两番同集号，两个文件名独立，仅星港获准模拟投稿");

        // Only the independent Worker may consume the two deliveries, including the later arrival.
        File.Copy(files[a],watches[a].ExpectedPath);
        await Host(async child=>{
            await Until(child,()=>db.WeekIntakeHistory().Single().Handed==1);
            var partial=db.WeekIntakeHistory().Single();
            Test(partial.Id==initial.Id&&partial.Pending==1&&partial.Items.Single(x=>x.Show==a).IntakeId>0&&
                partial.Items.Single(x=>x.Show==b).Waiting&&db.Intakes().Single().Show==a,
                "星港先到即交接，云帆留在同批等待，不借用同集号文件");
            File.Copy(files[b],watches[b].ExpectedPath);
            await Until(child,()=>db.RenderJobs().Count(j=>j.State=="completed")==2&&db.Deliveries().Any(d=>d.State=="回读一致"));
        });

        var finished=db.WeekIntakeHistory().Single();
        Test(finished.Id==initial.Id&&finished is {Pending:0,Handed:2,Bound:1}&&
            finished.Items.Select(x=>x.IntakeId).Distinct().Count()==2&&db.Control().Intent=="stopped",
            "晚到集完成后正常停机，两份交接凭据归入原批次");
        var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        foreach(var part in finished.Items){
            var id=part.Show;
            var intake=db.Intakes().Single(x=>x.Id==part.IntakeId);
            var row=db.ReadDesk(id,1).Filter("成片记录").Single();
            var watch=watches[id];
            Test(part.Id==watch.Id&&part.Provider==preview.Items.Single(x=>x.Row.Show==id).Row.Provider&&
                part.Season==1&&part.Episode==3&&intake.Show==id&&intake.FirstSeen==watch.Gap.FirstSeen&&
                row.Episode==3&&row.Origin==part.Provider&&row.IntakeId==intake.Id&&row.Submission==(id==a?"模拟回读一致":"—")&&
                intake.Digest==hashes[id]&&MediaEngine.Hash(intake.Local)==hashes[id]&&MediaEngine.Hash(watch.ExpectedPath)==hashes[id],
                $"{id} 收件、首次缺集时间、来源、成片台和投稿权限逐集对应");
            var render=db.RenderJobs().Single(x=>x.Id==intake.RenderId);
            var media=await probe.Probe(render.Output,ct);
            var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
            using var clip=await db.VerifyDeskClip(id,1,3,row.IntakeId,true);
            Test(render.State=="completed"&&media.Audio&&Math.Abs(media.Duration-2)<0.4&&clip.Bytes==new FileInfo(render.Output).Length&&
                evidence.SourceHash==hashes[id]&&evidence.TailHash==tailHash&&evidence.OutputHash==MediaEngine.Hash(render.Output),
                $"{id} 独立拼接的音轨、时长、正片、尾段与成片指纹通过核对");
        }
        var transfer=db.Transfers().Single();
        var delivery=db.Deliveries().Single();
        var submission=db.Submissions().Single();
        var renderA=db.RenderJobs().Single(x=>x.Id==db.Intakes().Single(i=>i.Show==a).RenderId);
        var response=(await new DurableOfflinePlatform(path+".simulated-platform.db").Find(submission.Account,submission.Attempt,ct)).Single();
        Test(transfer.RenderId==renderA.Id&&transfer.Percent==100&&transfer.Total==new FileInfo(renderA.Output).Length&&
            delivery.RenderId==renderA.Id&&delivery.State=="回读一致"&&delivery.Hash==MediaEngine.Hash(renderA.Output)&&
            submission is {Show:a,Season:1,Episode:3,State:"accepted"}&&submission.Version==delivery.Hash&&
            response.Code==0&&response.Aid>0&&response.Aid==submission.Aid&&response.Bvid==submission.Bvid&&delivery.Aid==response.Aid,
            "仅星港成片进入模拟平台，独立回读双编号、版本与传输字节一致");

        await Host(async child=>{
            if(db.Control().Intent!="stopped")throw new InvalidOperationException("重开周收件后台不应自行运行");
            await RuntimePaths.Send(path,"run-queue");
            await Task.Delay(2800,ct);
            Test(!child.HasExited&&db.Control().Intent=="simulation"&&s.Board().Filter("可投递","").Length==0,
                "重启后台并再次运行队列，已交接两集不再列为可投递");
        });
        using var reopened=new Store(path);
        Test(reopened.Control().Intent=="stopped"&&reopened.WeekIntakeHistory().Single().Items.SequenceEqual(finished.Items)&&
            reopened.Inbox().Count==2&&reopened.Intakes().Count==2&&reopened.RenderJobs().Count==2&&reopened.Jobs().Count==0&&
            reopened.Transfers().Count==1&&reopened.Deliveries().Count==1&&reopened.Submissions().Single()==submission&&
            reopened.SubmissionTrace(submission).Steps.Count(x=>x.Stage=="准备提交")==1&&
            hashes.All(x=>MediaEngine.Hash(files[x.Key])==x.Value)&&MediaEngine.Hash(s.Tail)==tailHash,
            "重开数据库批次明细不变，无重复收件、出片、投稿或标签任务，合成素材未改动");
    }
}
