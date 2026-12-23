using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

public static class EditionWorkerTests {
    public static async Task Run(string root,string examples,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"版本后台 · "+label);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        var media=Directory.CreateDirectory(Path.Combine(root,"ed-"+Guid.NewGuid().ToString("N"))).FullName;
        await WeekLabAssets.PrepareRenderAsync(media,DateTimeOffset.UtcNow,ffmpeg,ct);
        using var box=new EditionSandbox(root,examples,ffmpeg);
        var db=box.Db;
        string show=box.Show;
        int season=box.Season,episode=box.Episode;
        File.Copy(Path.Combine(media,"tail","tail.mp4"),box.Tail,true);
        var input=Path.Combine(media,"input",show+".mp4");
        var inputHash=MediaEngine.Hash(input);
        var tailHash=MediaEngine.Hash(box.Tail);

        void Select(string mode)=>db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,season,ct),mode,false,ct),ct);
        var initial=db.SourceRoutes(show,season).Single(x=>x.Episode==episode);
        Select("仅简中");
        var chosen=db.SourceRoutes(show,season).Single(x=>x.Episode==episode);
        Test(initial.Source==box.First&&initial.Line=="繁中"&&chosen.Source==box.Second&&chosen.Line=="简中"&&
            chosen.Alternatives==0&&!db.Inbox().Any()&&!db.Jobs().Any(),
            "严格模式将第三集从首选繁中切至第二来源简中，仅改偏好不创建任务");

        box.Start();
        var week=db.ReadWeek(season,ct);
        var board=db.ReadWeekReceiving(week,week.Rows,ct);
        var row=board.Rows.Single(r=>r.Show==show&&r.Episode==episode);
        Test(row.Eligible&&row.CanBind&&row.Provider==chosen.Provider&&row.Line==chosen.Line+" · "+chosen.OriginalLabel,
            "周表第三集使用第二来源线路和原集号，允许本机模拟绑定");
        var present=Path.Combine(box.Folder,row.FileName);
        File.Copy(input,present);
        bool denied=false;
        try{db.PreviewWeekEnrollment(board,[row with{Provider=initial.Provider,Line=initial.Line+" · "+initial.OriginalLabel}],box.Folder,box.Tail,ct);}
        catch(InvalidOperationException){denied=true;}
        Test(denied&&!db.WeekIntakeHistory().Any()&&!db.Inbox().Any(),
            "同名文件已在场也不能把被筛掉的繁中来源写回投递凭据");
        var pending=db.PreviewWeekEnrollment(board,[row],box.Folder,box.Tail,ct);
        long id=db.EnrollWeek(pending,[show],ct).Single();
        var part=db.WeekIntakeHistory().Single().Items.Single();
        Test(pending.Items.Single().Present&&part.Id==id&&part.Waiting&&part.Bind&&part.Provider==chosen.Provider&&
            part.Show==show&&part.Episode==episode&&db.Inbox().Single().ExpectedPath==present,
            "只登记星港第三集，等待账和模拟授权均绑定简中来源");

        await ProcessQueue(box,worker,ct);
        var intake=db.Intakes().Single();
        var handed=db.WeekIntakeHistory().Single().Items.Single();
        Test(db.Control().Intent=="stopped"&&handed.Id==id&&handed.Status=="已交接"&&handed.Provider==chosen.Provider&&
            handed.IntakeId==intake.Id&&intake.Show==show&&intake.Episode==episode&&
            intake.Digest==inputHash&&MediaEngine.Hash(intake.Local)==inputHash,
            "独立后台按简中凭据完成唯一交接，副本摘要等于投递合成片并正常停机");
        var render=db.RenderJobs().Single();
        var evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
        var outputHash=MediaEngine.Hash(render.Output);
        var probe=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        var result=await probe.Probe(render.Output,ct);
        var source=await probe.Probe(input,ct);
        var tail=await probe.Probe(box.Tail,ct);
        Test(render.Id==intake.RenderId&&render.State=="completed"&&evidence.SourceHash==inputHash&&
            evidence.TailHash==tailHash&&evidence.OutputHash==outputHash&&result.Audio&&
            Math.Abs(result.Duration-source.Duration-tail.Duration)<0.4,
            "真实拼接合成片和尾段，复核成片音轨、合计时长及三份摘要");
        var attempt=db.Submissions().Single();
        var delivery=db.Deliveries().Single();
        var transfer=db.Transfers().Single();
        var receipt=ProofPlatform.Read(box.Database,attempt.Account,attempt.Attempt,ct).Single();
        Test(attempt.Show==show&&attempt.Episode==episode&&attempt.Season==season&&attempt.State=="accepted"&&
            attempt.Version==outputHash&&delivery.Hash==outputHash&&delivery.State=="回读一致"&&delivery.Attempt==attempt.Attempt&&
            transfer.RenderId==render.Id&&transfer.Total==new FileInfo(render.Output).Length&&transfer.Percent==100&&
            receipt.Code==0&&receipt.Aid==attempt.Aid&&receipt.Bvid==attempt.Bvid,
            "简中来源成片完整传输至独立模拟平台，唯一受理双编号与版本一致");

        Select("不限");
        using var reopened=new Store(box.Database);
        var desk=reopened.ReadDesk(show,season).Rows.Single(x=>x.Episode==episode);
        Test(desk.Route?.Source==initial.Source&&desk.Origin==chosen.Provider&&desk.IntakeId==intake.Id&&
            !desk.CanReceive&&desk.Submission=="模拟回读一致"&&reopened.WeekIntakeHistory().Single().Items.Single()==handed,
            "恢复不限后重开首选回到繁中，历史仍属简中，不能重新接收已完成集");
        var sheet=await reopened.VerifyDeliveryProof(reopened.ReadDeliveryProof(show,season,[episode],ct),token:ct);
        var proof=sheet.Rows.Single();
        Test(sheet.Verified&&proof.Confirmed&&proof.Origin==chosen.Provider&&proof.Digest==outputHash&&
            proof.Aid==attempt.Aid&&proof.Bvid==attempt.Bvid&&proof.Day==attempt.AcceptedDay&&
            reopened.Submissions().Single()==attempt&&reopened.Control().Intent=="stopped"&&!reopened.Jobs().Any()&&
            MediaEngine.Hash(present)==inputHash&&MediaEngine.Hash(box.Tail)==tailHash,
            "改回原顺序不重投，仍可独立核验原成片、原受理及上海完成日，投递件和尾段未改动");
    }

    static async Task ProcessQueue(EditionSandbox box,string worker,CancellationToken ct){
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--db");
        start.ArgumentList.Add(box.Database);
        using var child=Process.Start(start)??throw new IOException("无法启动版本选源测试后台。");
        var db=box.Db;
        try{
            await RuntimePaths.Send(box.Database,"status").WaitAsync(ct);
            while(!db.Deliveries().Any(x=>x.State=="回读一致")){
                if(child.HasExited||db.Control().Intent!="simulation"||db.RenderJobs().Any(x=>x.State=="failed")||
                    db.Inbox().Any(x=>x.Status is "待核实" or "已关闭" or "已失效")||
                    db.Deliveries().Any(x=>x.State.StartsWith("需核实",StringComparison.Ordinal)))
                    throw new InvalidOperationException("版本后台未能完成交接、渲染或模拟回读："+db.Inbox().Single().Note);
                await Task.Delay(250,ct);
            }
            await RuntimePaths.Send(box.Database,"shutdown").WaitAsync(ct);
            if(!child.WaitForExit(10000)||child.ExitCode!=0)throw new IOException("版本选源测试后台未正常停机。");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(box.Database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(5000)&&!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
            }
        }
    }
}
