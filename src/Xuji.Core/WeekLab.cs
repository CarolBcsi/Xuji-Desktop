using System.Diagnostics;
using System.Text.Json;

namespace Xuji.Core;

public sealed record WeekLabStep(string Stage,string Show,string Detail);
public sealed record WeekLabClip(string Show,string Title,string Provider,int Episode,string Output,string Hash,long Bytes,long Aid,string Bvid);
public sealed record WeekLabResult(string Root,WeekLabClip[] Clips,WeekLabStep[] Steps,bool Simulated);

public static class WeekLab {
    const string A="WeekA40",B="WeekB40";
    public static Task<WeekLabResult> RunAsync(string worker,string ffmpeg,bool simulate,IProgress<WeekLabStep> progress,CancellationToken token)=>
        Task.Run(()=>Run(worker,ffmpeg,simulate,progress,token),token);

    static void Ensure(bool ok,string note){
        if(!ok)throw new InvalidOperationException(note);
    }
    static void VerifyTools(string worker,string ffmpeg){
        if(!Path.IsPathFullyQualified(worker)||worker.StartsWith(@"\\")||
            new DriveInfo(Path.GetPathRoot(worker)!).DriveType!=DriveType.Fixed||!Path.GetFileName(worker).Equals("Xuji.Worker.exe",StringComparison.OrdinalIgnoreCase)||
            !File.Exists(worker))throw new InvalidOperationException("缺少独立后台，请使用完整安装目录。");
        if(!EnvironmentCheck.Pair(ffmpeg))throw new InvalidOperationException("请选择可信的本机 FFmpeg 和同目录的 FFprobe。");
        var here=typeof(Store).Assembly.Location;
        var other=Path.Combine(Path.GetDirectoryName(worker)!,"Xuji.Core.dll");
        foreach(var file in new[]{worker,other,ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")}){
            if(file==ffmpeg)ShelfFiles.Folder(Path.GetDirectoryName(file)!);
            MediaEngine.RejectLinks(file);
        }
        Ensure(File.Exists(other)&&MediaEngine.Hash(here)==MediaEngine.Hash(other),"独立后台与当前桌面不是同一构建。");
    }

    static async Task<WeekLabResult> Run(string worker,string ffmpeg,bool simulate,IProgress<WeekLabStep> progress,CancellationToken external){
        external.ThrowIfCancellationRequested();
        VerifyTools(worker,ffmpeg);
        var work=MediaLibraryPaths.Enabled||RuntimePaths.TestDirectory==null&&Path.GetTempPath().StartsWith("C:",StringComparison.OrdinalIgnoreCase)
            ?MediaLibraryPaths.PrepareFolder(Path.Combine(MediaLibraryPaths.MediaWorkRoot,"演练"))
            :ShelfFiles.Folder(Path.GetTempPath());
        string root=Path.Combine(work,"xuji-week-lab-"+Guid.NewGuid().ToString("N"));
        if(Path.Exists(root))throw new IOException("演练目录已存在。");
        Directory.CreateDirectory(root);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(external);
        budget.CancelAfter(TimeSpan.FromMinutes(3));
        var ct=budget.Token;
        var steps=new List<WeekLabStep>();
        void Mark(string stage,string show,string detail){
            var row=new WeekLabStep(stage,show,detail);
            steps.Add(row);progress.Report(row);
            ct.ThrowIfCancellationRequested();
        }
        var pins=new List<FileStream>();
        try{
            await WeekLabAssets.PrepareRenderAsync(root,DateTimeOffset.UtcNow,ffmpeg,ct);
            var path=Path.Combine(root,"queue","offline.db");
            string input=Path.Combine(root,"input"),tail=Path.Combine(root,"tail","tail.mp4");
            var hashes=new Dictionary<string,string>();
            foreach(var id in new[]{A,B,"tail"}){
                var name=id=="tail"?tail:Path.Combine(input,id+".mp4");
                var pin=File.OpenRead(name);
                pins.Add(pin);Store.CheckLabPin(pin);
                hashes.Add(id,MediaEngine.Hash(name));
            }
            Mark("准备","",root);
            using var db=new Store(path);
            if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
            var week=Path.Combine(root,"weekly");
            db.UpsertLibraryShow(A,"星港","星港",[],"");
            db.UpsertLibraryShow(B,"云帆","云帆",[],"");
            db.SetPermission(A,"tracking",true);db.SetPermission(B,"tracking",true);
            db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(week,"calendar.json"))));
            var sheet=db.ReadWeek(1,ct);
            Ensure(db.BindWeek(sheet,sheet.Rows,ct)==2,"名单关联不完整。");
            sheet=db.ReadWeek(1,ct);
            var preview=db.PreviewWeek(sheet,sheet.Filter(0,"","可联搜"),week,token:ct);
            Ensure(db.ApplyWeek(preview)==6,"整周联搜未找到两部番的六条线路。");
            Mark("联搜","","两部番已按日历关联，核对六条本地线路。");
            var now=DateTimeOffset.UtcNow;
            var catalog=new LocalCatalog().Load(Path.Combine(root,"catalog"),false,ct);
            var scan=db.RecordScan(catalog,now,ct);
            Ensure(scan is {Valid:2,Failed:0,Skipped:0,Unchecked:0},"独立目录缺页，请重试。");
            foreach(var d in db.Discoveries(now)){
                Ensure(d.Id is A or B&&d.Status=="待核准","独立目录与名单不符。");
                db.ConfirmDiscovery(d.Site,d.Id,d.Season,now,d);
                db.SetPermission(d.Id,"download",true);
            }
            db.ConfigureEncoder(ffmpeg);
            db.SetDispatch(new(simulate?WorkMode.Auto:WorkMode.Prepare,PriorityMode.Normal));
            if(simulate)db.SetPermission(A,"upload",true);
            // Stopped queues never grant work. Check the evidence first and
            // let ReadWeekReceiving check actual eligibility only after start.
            foreach(var id in new[]{A,B}){
                var evidence=db.ReadEpisodeEvidence("FSDM",id,1,now);
                var d=evidence.Detail;
                Ensure(evidence.Bound&&d.Episodes.Except(d.Local.Concat(d.Rendered).Concat(d.Published).Concat(d.Review))
                    .SequenceEqual([3]),"本地库存与目录缺口不符。");
            }
            Mark("缺集","","星港和云帆各缺第 3 集。"+(simulate?"仅星港允许模拟投稿。":"仅准备，不投稿。"));
            var start=new ProcessStartInfo(worker){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
            // The child validates the database as a direct child of its private
            // temporary directory. Do not change the desktop's process environment.
            start.Environment["TMP"]=start.Environment["TEMP"]=work;
            start.ArgumentList.Add("--week-lab");start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new IOException("无法启动演练后台。");
            var clips=new List<WeekLabClip>();
            try{
                await RuntimePaths.Send(path,"status").WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                await RuntimePaths.Send(path,"run-queue").WaitAsync(ct);
                sheet=db.ReadWeek(1,ct);
                var board=db.ReadWeekReceiving(sheet,sheet.Rows,ct);
                var selected=board.Filter("可投递","");
                Ensure(board.Rows.Length==9&&selected.Length==2&&selected.All(x=>x.Episode==3&&x.CanBind==(simulate&&x.Show==A))&&
                    selected.Single(x=>x.Show==A).Provider.Contains("FSDM")&&selected.Single(x=>x.Show==B).Provider=="xfdmnext",
                    "分集、来源或投递权限不符。");
                var drop=Path.Combine(root,"drop");
                Store.ExportWeekReceipt(Path.Combine(root,"合成投递清单.csv"),selected);
                var enrollment=db.PreviewWeekEnrollment(board,selected,drop,tail,ct);
                Ensure(enrollment.Items.All(x=>!x.Present)&&db.EnrollWeek(enrollment,simulate?[A]:[],ct).Length==2,
                    "演练投递目录或收件范围发生变化。");
                Mark("登记","","已核对 9 个分集，在独立库登记两份等待。");
                async Task Until(Func<bool> done){
                    while(!done()){
                        ct.ThrowIfCancellationRequested();
                        Ensure(!child.HasExited&&db.Control().Intent=="simulation","演练后台提前停止。");
                        Ensure(!db.Inbox().Any(i=>i.Status is "待核实" or "已关闭" or "已失效"),"合成件交接未通过复核。");
                        Ensure(!db.RenderJobs().Any(i=>i.State=="failed"),"出片失败，请核对媒体工具。");
                        await Task.Delay(200,ct);
                    }
                }
                foreach(var row in selected.OrderBy(x=>x.Show)){
                    ct.ThrowIfCancellationRequested();
                    var temp=Path.Combine(drop,row.FileName+".part");
                    var target=ShelfFiles.Sample(drop,row.FileName);
                    File.Copy(Path.Combine(input,row.Show+".mp4"),temp);
                    using(var moving=File.Open(temp,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                        Store.CheckLabPin(moving);
                        Ensure(MediaEngine.Hash(temp)==hashes[row.Show],"演练文件复制不完整。");
                        File.Move(temp,target,false);
                        var held=File.OpenRead(target);
                        pins.Add(held);Store.CheckLabPin(held);
                        Ensure(MediaEngine.Hash(target)==hashes[row.Show],"合成件已变化。");
                    }
                    await Until(()=>db.WeekIntakeHistory().Single().Items.Any(i=>i.Show==row.Show&&i.IntakeId>0));
                    Ensure(db.Intakes().Single(i=>i.Show==row.Show).Digest==hashes[row.Show],"交接摘要与原合成件不符。");
                    Mark("交接",row.Show,$"{row.Title} · 第 3 集 · {row.Provider} · 余 {db.WeekIntakeHistory().Single().Pending} 集");
                }
                await Until(()=>db.RenderJobs().Count(r=>r.State=="completed")==2);
                var engine=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
                foreach(var row in selected.OrderBy(x=>x.Show)){
                    var intake=db.Intakes().Single(i=>i.Show==row.Show);
                    var render=db.RenderJobs().Single(r=>r.Id==intake.RenderId);
                    using var verified=await db.VerifyDeskClip(row.Show,1,3,intake.Id,true,ct);
                    var media=await engine.Probe(render.Output,ct);
                    var proof=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence);
                    var hash=MediaEngine.Hash(render.Output);
                    Ensure(proof!=null&&proof.OutputHash==hash&&proof.SourceHash==hashes[row.Show]&&proof.TailHash==hashes["tail"]&&
                        media.Audio&&media.Duration>0&&verified.Bytes>0,"拼接后音轨、时长或文件指纹不符。");
                    clips.Add(new(row.Show,row.Title,row.Provider,3,render.Output,hash,verified.Bytes,0,""));
                    Mark("成片",row.Show,$"{row.Title} · {media.Duration:F1} 秒 · 含音轨 · {verified.Bytes:N0} 字节 · 摘要一致");
                }
                if(simulate){
                    await Until(()=>db.Deliveries().Any(x=>x.State=="回读一致"));
                    var s=db.Submissions().Single();
                    var d=db.Deliveries().Single();
                    var t=db.Transfers().Single();
                    var answer=(await new DurableOfflinePlatform(path+".simulated-platform.db").Find(s.Account,s.Attempt,ct)).Single();
                    Ensure(s is {Show:A,Season:1,Episode:3,State:"accepted"}&&d.Show==A&&s.Version==clips[0].Hash&&
                        d.Hash==s.Version&&d.Attempt==s.Attempt&&d.Aid==s.Aid&&answer.Code==0&&answer.Aid==s.Aid&&answer.Bvid==s.Bvid&&
                        t.Percent==100&&t.RenderId==d.RenderId&&t.Total==clips[0].Bytes,"本机模拟回读不一致，禁止重复提交。");
                    clips[0]=clips[0] with{Aid=answer.Aid,Bvid=answer.Bvid};
                    Mark("回查",A,$"星港 · 模拟受理 {answer.Aid} / {answer.Bvid} · 字节和版本一致，非线上投稿。");
                }
                await RuntimePaths.Send(path,"shutdown").WaitAsync(ct);
                Ensure(child.WaitForExit(10000)&&child.ExitCode==0,"独立演练后台未正常退出。");
            }finally{
                if(!child.HasExited){
                    child.StandardInput.Close();
                    if(!child.WaitForExit(8000)){
                        if(!child.HasExited)child.Kill(entireProcessTree:true);
                        child.WaitForExit(5000);
                    }
                }
                if(db.Control().Intent!="stopped")db.Stop();
            }
            int expected=simulate?1:0;
            Ensure(db.Control().Intent=="stopped"&&db.WeekIntakeHistory().Single() is {Pending:0,Handed:2}&&
                db.Intakes().Count==2&&db.RenderJobs().Count==2&&db.Jobs().Count==0&&
                db.Deliveries().Count==expected&&db.Submissions().Count==expected&&db.Transfers().Count==expected,
                "停机核对发现异常任务或回执。");
            Mark("停机","","演练后台已退出；两份成片已保留。");
            return new(root,clips.ToArray(),steps.ToArray(),simulate);
        }catch(OperationCanceledException)when(!external.IsCancellationRequested&&ct.IsCancellationRequested){
            throw new InvalidOperationException("演练超过三分钟，请检查本机工具与磁盘后再试。");
        }catch(OperationCanceledException)when(!external.IsCancellationRequested){
            throw new InvalidOperationException("演练后台未及时响应，请核对安装和工具。");
        }finally{
            foreach(var pin in pins)pin.Dispose();
        }
    }
}
