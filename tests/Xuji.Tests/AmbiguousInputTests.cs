using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class AmbiguousInputTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"multi-source-"+Guid.NewGuid().ToString("N"))).FullName;
        var inputs=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var outputs=Directory.CreateDirectory(Path.Combine(root,"output")).FullName;
        var file=Path.Combine(root,"test.db");
        var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        var source=Path.Combine(inputs,"白昼 S1 第03集.mp4");
        var copy=Path.Combine(inputs,"白昼 第一季 第三话 (1).mp4");
        var other=Path.Combine(inputs,"白昼 S1 第03集 A.mp4");
        var tail=Path.Combine(inputs,"ending.mp4");
        foreach(var target in new[]{source,tail}){
            var color=target==source?"red":"blue";
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i","sine=frequency=420:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",target]);
        }
        var fingerprint=MediaEngine.Hash(source);
        var good=File.ReadAllBytes(source);
        var altered=good.ToArray();altered[^1]^=1;
        File.WriteAllBytes(copy,altered);File.Copy(tail,other);
        static bool Block(Action act){
            try{act();return false;}
            catch(InvalidOperationException ex){return ex.Message.Contains("冲突");}
        }
        using var db=new Store(file);
        var now=DateTimeOffset.UtcNow.AddSeconds(-2);
        const string show="SeriesA";
        var row=new SiteDetail(show,"白昼",1,"日本",1,"ok",[3,4,5],[],[],[],[]);
        db.RecordScan(new SiteScan("local","main",now,[1,2,3,4,5,6,7],[row]),now);
        db.ConfirmDiscovery("local",show,1,now);
        db.SetPermission(show,"tracking",true);db.SetPermission(show,"download",true);
        db.ConfigureEncoder(ffmpeg);db.StartDrill();
        var gaps=db.DiscoveryQueue(now);
        var third=gaps.Single(x=>x.Episode==3);
        check(Block(()=>db.AddIntake(third,source,tail,false))&&db.Intakes().Count==0,
            "03-16 同集同版等长不同哈希阻断手工接收");
        var direct=Path.Combine(outputs,"direct.mp4");
        check(Block(()=>db.EnqueueRender(show,copy,tail,direct,ffmpeg,probe))&&db.RenderJobs().Count==0,
            "03-16 选择冲突副本也不可从渲染入口绕过");
        var engine=new MediaEngine(ffmpeg,probe);
        bool blocked=false;
        try{await engine.Render(source,tail,direct);}catch(InvalidOperationException ex){blocked=ex.Message.Contains("冲突");}
        check(blocked&&!File.Exists(direct),"03-16 直接调用渲染器也拒绝冲突输入");

        var fourth=gaps.Single(x=>x.Episode==4);
        var inbox=Path.Combine(inputs,InboxItem.NameFor(fourth));
        var sibling=Path.Combine(inputs,"SeriesA-S01E04 (1).mp4");
        File.WriteAllBytes(inbox,good);File.WriteAllBytes(sibling,altered);
        db.WatchInbox([fourth],inputs,tail,false,db.Control().Generation);
        await db.PollInbox(default);
        using(var dbFixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString())){
            dbFixture.Open();
            using var cmd=dbFixture.CreateCommand();
            cmd.CommandText="UPDATE local_inbox SET due=0 WHERE state='复检'";
            cmd.ExecuteNonQuery();
        }
        await db.PollInbox(default);
        var watched=db.Inbox().Single();
        check(watched.Status=="待核实"&&watched.Note.Contains("冲突")&&db.Intakes().Count==0,
            "03-16 批量收件 S01E04 同版冲突不交接");

        File.WriteAllBytes(copy,good);
        var id=db.AddIntake(third,source,tail,false);
        check(id>0,"03-16 完全相同副本及独立 A 版不误阻断");
        File.WriteAllBytes(copy,altered);
        await db.ProcessIntake(default);
        var waiting=db.Intakes().Single();
        check(waiting.State=="review"&&waiting.Error.Contains("冲突")&&!File.Exists(waiting.Local)&&db.RenderJobs().Count==0,
            "03-16 排队后新增冲突转待核实，不接收不出片");
        check(Block(()=>db.RetryIntake(id))&&db.Intakes().Single().State=="review",
            "03-16 冲突解除前接收重试不重新排队");
        File.WriteAllBytes(copy,good);
        db.RetryIntake(id);await db.ProcessIntake(default);
        var ready=db.Intakes().Single();
        check(ready.State=="ready"&&MediaEngine.Hash(ready.Local)==fingerprint,"03-16 核实后正常转正");
        File.WriteAllBytes(copy,altered);
        await RenderQueueRunner.RunOne(file,default);
        var render=db.RenderJobs().Single();
        check(render.State=="needs_review"&&render.Error.Contains("冲突")&&!File.Exists(render.Output),
            "03-16 受管副本渲染前重新检查原接收目录");
        check(Block(()=>db.RetryRenderJob(render.Id))&&db.RenderJobs().Single().State=="needs_review",
            "03-16 暂未解除多源歧义，不允许后台重新渲染");
        File.WriteAllBytes(copy,good);
        db.RetryRenderJob(render.Id);await RenderQueueRunner.RunOne(file,default);
        check(db.RenderJobs().Single().State=="completed"&&File.Exists(render.Output),
            "03-16 解除冲突后允许真实 FFmpeg 生成成片");
        bool finalHold=false;
        try{
            await engine.Render(source,tail,direct,allowPublish:()=>{File.WriteAllBytes(copy,altered);return true;});
        }catch(InvalidOperationException ex){finalHold=ex.Message.Contains("冲突");}
        check(finalHold&&!File.Exists(direct),"03-16 渲染过程中出现冲突不发布正式文件");

        var ordinary=Path.Combine(inputs,"original.mp4");
        File.Copy(source,ordinary);
        check(db.AddIntake(gaps.Single(x=>x.Episode==5),ordinary,tail,false)>0,
            "03-16 普通未识别文件名仍可明确指定接收");
        var sandbox=CleanupSandbox.TestFolder(root);
        sandbox.Generate();
        var training=sandbox.Preview().First(x=>x.CanHold);
        bool guarded=false;
        try{sandbox.Hold(training with{Path=source,Hash=fingerprint,Bytes=good.Length});}
        catch(InvalidOperationException){guarded=true;}
        check(guarded&&sandbox.Preview().All(x=>Path.GetExtension(x.Path)==".fixture")&&
            MediaEngine.Hash(source)==fingerprint&&File.ReadAllBytes(copy).SequenceEqual(altered)&&
            File.ReadAllBytes(sibling).SequenceEqual(altered),"03-16 隔离演练只认可固定样本，真实路径和冲突副本均未改动");
        db.Stop();
    }
}
