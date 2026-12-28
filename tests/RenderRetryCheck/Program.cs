using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!OperatingSystem.IsWindows()||Path.GetPathRoot(Path.GetTempPath())?.ToUpperInvariant()==@"C:\")
    throw new InvalidOperationException("请用非系统盘的 Windows 临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-RenderRetry-");
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root.FullName,name)).FullName;
RuntimePaths.TestDirectory=Folder("Data");
void Check(bool ok,string text){
    if(!ok)throw new InvalidOperationException(text);
    Console.WriteLine("PASS "+text);
}
bool Blocked(Action action){
    try{action();return false;}
    catch(Exception e)when(e is IOException or InvalidOperationException or OperationCanceledException){return true;}
}
try{
    string database=RuntimePaths.Database;
    using var db=new Store(database);
    string source=Path.Combine(Folder("原片"),"正片.mp4"),tail=Path.Combine(Folder("尾段"),"尾段.mp4"),
        target=Path.Combine(Folder("出片"),"完成.mp4");
    // No executable, codec or account required. The byte fixtures are only used for hashing.
    using(var stream=File.Create(source))stream.SetLength(96L*1024*1024);
    File.WriteAllText(tail,"尾段原始内容");
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    long id=db.EnqueueRender(db.EnsureMediaFixture(),source,tail,target,source,tail);
    RenderJob Current()=>db.RenderJobs().Single();
    int Events(string code)=>db.Events().Count(x=>x.Kind==code);
    Check(!db.CancelRenderJob(id,9,"queued")&&!db.CancelRenderJob(id,0,"running")&&Events("RENDER_CANCEL_REQUEST")==0,
        "过期代次和错误状态不会产生虚假取消记录");
    Check(db.CancelRenderJob(id,0,"queued")&&Current().State=="cancelled","排队任务立即取消");
    db.CancelRenderJob(id);
    Check(Events("RENDER_CANCEL_REQUEST")==1,"重复取消不再写事件");
    Check(!db.RetryRenderJob(id,1,"cancelled")&&!db.RetryRenderJob(id,0,"needs_review"),"过期快照不能重试");
    using(var cancel=new CancellationTokenSource()){
        cancel.Cancel();
        Check(Blocked(()=>db.RetryRenderJob(id,0,"cancelled",cancel.Token))&&Current().State=="cancelled","取消的复核不入队");
    }
    File.WriteAllText(tail,"已变更");
    Check(Blocked(()=>db.RetryRenderJob(id))&&Current().State=="cancelled","尾段替换阻止沿用旧凭据");
    File.WriteAllText(tail,"尾段原始内容");
    File.WriteAllText(target,"已有成片");
    Check(Blocked(()=>db.RetryRenderJob(id))&&File.ReadAllText(target)=="已有成片","已存在的成片不会被覆盖");
    File.Delete(target);
    var snapshot=Current();
    db.SetRenderLock(snapshot,true);
    Check(Blocked(()=>db.RetryRenderJob(id))&&Current()==snapshot,"锁定任务保持原状态");
    db.SetRenderLock(snapshot,false);
    Task<bool> CheckAsync()=>Task.Run(()=>{
        using var other=new Store(database);
        return Blocked(()=>other.RetryRenderJob(id,0,"cancelled"));
    });
    static bool Locked(string path){
        try{using var write=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);return false;}
        catch(IOException){return true;}
    }
    async Task DuringHash(Action change,string message){
        var attempt=CheckAsync();
        bool held=SpinWait.SpinUntil(()=>attempt.IsCompleted||Locked(tail),TimeSpan.FromSeconds(5))
            &&!attempt.IsCompleted&&Locked(source);
        if(held)change();
        bool rejected=await attempt;
        Check(held&&rejected&&Current().State=="cancelled"&&Events("RENDER_RETRY")==0,message);
    }
    await DuringHash(()=>db.SetRenderLock(snapshot,true),"核对时两个文件保持只读，另一连接可即时加锁，复核后不入队");
    db.SetRenderLock(snapshot,false);
    await DuringHash(()=>File.WriteAllText(target,"其他任务已生成"),"校验期间出现同名输出时再次检查并保留文件");
    Check(File.ReadAllText(target)=="其他任务已生成","并发生成的文件仍完好");
    File.Delete(target);
    await DuringHash(db.Stop,"校验期间停止后台可取消重试，不产生重试记录");
    Check(db.RetryRenderJob(id,0,"cancelled")&&Current().State=="queued"&&Events("RENDER_RETRY")==1,
        "完整回读一致后只入队一次");
    db.StartDrill();
    var running=db.ClaimRender()??throw new InvalidOperationException("未领取本机测试任务");
    Check(db.CancelRenderJob(id,running.Generation,"running")&&!db.CancelRenderJob(id,running.Generation,"running")&&
        Current().State=="running"&&Current().Error=="CANCEL_REQUESTED","执行中只发送一次取消请求并等待后台确认");
    db.FinishRender(running,null,"CANCELLED");
    Check(Current().State=="cancelled","收到后台取消确认后转为已取消");
    db.RetryRenderJob(id);
    var next=db.ClaimRender()??throw new InvalidOperationException("未重新领取任务");
    db.RecoverInterruptedRenders();
    Check(Current().State=="needs_review"&&db.RetryRenderJob(id,next.Generation,"needs_review"),"中断任务重试仍核对输入凭据");
    var pending=db.ClaimRender()??throw new InvalidOperationException("未领取取消测试任务");
    db.CancelRenderJob(pending.Id);
    db.RecoverInterruptedRenders();
    db.Stop();
    db.StartDrill();
    Check(Current().State=="cancelled"&&db.ClaimRender()==null,"取消后后台意外中断，新代次仍保留取消决定");
    db.Stop();
    Check(db.Control().Intent=="stopped"&&!db.NativePosts(10).Any()&&!db.Submissions().Any()&&!File.Exists(target),
        "隔离库已停止，没有实际出片或投稿");
    if(args.Length==1){
        var now=DateTimeOffset.UtcNow.AddMinutes(-2);
        SiteDetail show=new("offlineQ","演示番",2,"日本",2,"ok",[1,2,3,4,5,6],[1,2,4],[],[],[]);
        db.RecordScan(new SiteScan("offline","main",now,[1,2,3,4,5,6,7],[show]),now);
        db.ConfirmDiscovery("offline","offlineQ",2,now);
        db.SetPermission("offlineQ","tracking",true);
        db.SetPermission("offlineQ","download",true);
        db.ConfigureEncoder(args[0]);
        db.StartDrill();
        string clip=Path.Combine(Folder("接收"),"片源.mp4");
        var metadata=Path.Combine(root.FullName,"chapter.ffmeta");
        File.WriteAllText(metadata,";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=850\ntitle=Example\n");
        await MediaEngine.Run(args[0],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=470:sample_rate=48000","-f","ffmetadata","-i",metadata,"-map","0:v:0","-map","1:a:0","-map_chapters","2","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",clip]);
        db.AddIntake(db.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==3),clip,clip,false);
        await db.ProcessIntake(default);
        var managed=db.ClaimRender()??throw new Exception("未领取接收任务");
        db.FinishRender(managed,null,"CANCELLED_OR_STOPPED");
        Check(db.ClaimRender()==null,"同代次不反复重试");
        db.Stop();
        db.StartDrill();
        db.SetScopePaused("preparation","",true);
        Check(db.ClaimRender()==null,"暂停时不恢复");
        db.SetScopePaused("preparation","",false);
        var resumed=db.ClaimRender();
        Check(resumed?.Id==managed.Id&&resumed.Error==""&&resumed.Generation>managed.Generation&&
            Events("RENDER_RESUMED")==1&&db.ClaimRender()==null,"新代次仅恢复一次仍缺集且输入一致的接收任务");
        const string old="验片未通过：需要 MP4、单路 8 位 H.264 视频与单路 AAC 音频。";
        db.FinishRender(resumed!,null,old);
        Task<RenderJob?> Recover()=>db.TryClaimLegacyChapterAsync(db.Control().Generation,default);
        Check(await Recover()==null,"旧格式验片失败不得在同一代次重复领取");
        db.Stop();
        Check(await Recover()==null,"明确停止后不自动重试");
        db.StartDrill();
        db.SetScopePaused("preparation","",true);
        Check(await Recover()==null,"准备暂停时不探测或领取旧验片任务");
        db.SetScopePaused("preparation","",false);
        Check(await Recover()==null,"权限未就绪的候选按分钟退避，不随 Worker 每次空轮询扫描");
        db.Stop();
        db.StartDrill();
        var failed=db.RenderJobs().Single(j=>j.Id==managed.Id);
        db.SetRenderLock(failed,true);
        Check(await Recover()==null,"用户锁定的旧版章节任务不恢复");
        db.SetRenderLock(failed,false);
        db.Stop();
        db.StartDrill();
        Directory.CreateDirectory(Path.GetDirectoryName(managed.Output)!);
        File.WriteAllText(managed.Output,"保留");
        Check(await Recover()==null&&File.ReadAllText(managed.Output)=="保留","已有同名成片不覆盖");
        File.Delete(managed.Output);
        db.Stop();
        db.StartDrill();
        var bytes=File.ReadAllBytes(managed.Source);
        try{
            var altered=bytes.ToArray();
            altered[altered.Length/2]^=1;
            File.WriteAllBytes(managed.Source,altered);
            Check(await Recover()==null&&db.RenderJobs().Contains(failed),"同长度原片被改动仍然保留原错误");
        }finally{File.WriteAllBytes(managed.Source,bytes);}
        db.Stop();
        db.StartDrill();
        Check(await db.TryClaimLegacyChapterAsync(failed.Generation,default)==null,"过期 Worker 不能领取章节恢复");
        var fixedJob=await Recover()??throw new Exception("缺少有章节的旧版受管任务");
        Check(fixedJob.Id==managed.Id&&fixedJob.State=="running"&&fixedJob.Error==""&&
            fixedJob.Generation==db.Control().Generation&&Events("RENDER_CHAPTER_RETRY")==1&&await Recover()==null,
            "仅精确旧错误、原片章节和完整凭据共同核实后原子领取一次");
        db.FinishRender(fixedJob,null,old);
        db.Stop();
        db.StartDrill();
        using(var reopened=new Store(database)){
            Check(await reopened.TryClaimLegacyChapterAsync(db.Control().Generation,default)==null&&
                Events("RENDER_CHAPTER_RETRY")==1&&!reopened.Submissions().Any()&&!File.Exists(managed.Output),
                "重开后旧错误重现不再自动恢复，不制造成片或投稿");
        }
        db.Stop();
    }
}finally{
    SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
       root.Name.StartsWith("Xuji-RenderRetry-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
}
