using Xuji.Core;

if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请指定 E 盘隔离测试目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Quality-");
RuntimePaths.TestDirectory=root.FullName;
int count=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
    count++;
}
try{
    string folder=root.CreateSubdirectory("原片").FullName;
    string file=Path.Combine(folder,"第1话.mp4");
    DateTime stamp=new(2025,1,20,1,2,3,DateTimeKind.Utc);
    void Restore(){
        File.WriteAllBytes(file,[1,2,3]);
        File.SetLastWriteTimeUtc(file,stamp);
    }
    Restore();
    var snapshot=new LocalEpisodeFile("样本",1,file,3,stamp);
    void Seed()=>LocalProgrammeQuality.Remember(file,1280,720);
    bool HasHint()=>LocalProgrammeQuality.Issue(snapshot)?.Contains("1080p")==true;
    Seed();
    Check(HasHint()&&LocalProgrammeQuality.KnownLow(file),"低清提示和排片标记一致");
    Check(LocalProgrammeQuality.Issue(snapshot with{Bytes=4})==null&&HasHint(),"不同步的盘点快照不删除有效提示");
    string elsewhere=Path.Combine(root.FullName,"离线");
    Directory.Move(folder,elsewhere);
    Check(!LocalProgrammeQuality.TryGet(file,out _,out _)&&HasHint(),"父目录不可达时暂不使用，保留原记录");
    Directory.Move(elsewhere,folder);
    Check(LocalProgrammeQuality.KnownLow(file),"目录恢复后原记录仍生效");
    File.WriteAllBytes(file,[9,8,7,6]);
    File.SetLastWriteTimeUtc(file,stamp);
    Check(LocalProgrammeQuality.Issue(file)==null&&!HasHint(),"同一时间戳但大小变化，旧记录已移除");
    Restore();
    Check(!LocalProgrammeQuality.KnownLow(file),"恢复相同元数据不复活旧记录");
    Seed();
    File.SetLastWriteTimeUtc(file,stamp.AddMinutes(1));
    Check(!LocalProgrammeQuality.TryGet(file,out _,out _)&&!HasHint(),"长度相同但时间戳变化，旧记录已移除");
    Restore();
    Seed();
    File.Delete(file);
    Check(!LocalProgrammeQuality.KnownLow(file)&&!HasHint(),"父目录可达且文件删除，旧记录已移除");
    Restore();
    LocalProgrammeQuality.Remember(file,1920,1080);
    Check(LocalProgrammeQuality.TryGet(file,out int w,out int h)&&w==1920&&h==1080&&
        !LocalProgrammeQuality.KnownLow(file)&&!HasHint(),"同路径新原片按当前画幅排片");
    try{
        await LocalProgrammeQuality.ProbeAsync(file,"",default,refresh:true);
        throw new Exception("强制核验误用排片记录");
    }catch(InvalidOperationException ex)when(ex.Message.Contains("ffprobe")){
        Check(LocalProgrammeQuality.TryGet(file,out _,out _),"强制核验仍需真实工具，工具未配置不影响原记录");
    }
    // An exclusive read fails before any process can start. All other probes
    // use an invalid encoder so that they only exercise the cache boundary.
    var encoder=Path.Combine(root.FullName,"ffmpeg.exe");
    File.WriteAllBytes(encoder,[]);
    File.WriteAllBytes(Path.Combine(root.FullName,"ffprobe.exe"),[]);
    var clock=new ProbeClock();
    var cooldown=TimeSpan.FromMinutes(2);
    async Task<string> Busy(bool refresh=false){
        using var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None);
        try{await LocalProgrammeQuality.ProbeAsync(file,encoder,default,refresh,clock);}
        catch(LocalProgrammeException ex)when(ex.InnerException is IOException){return ex.Message;}
        throw new Exception("文件独占期间不应取得媒体信息");
    }
    async Task<bool> ProbeDeferred(){
        try{await LocalProgrammeQuality.ProbeAsync(file,"",default);}
        catch(LocalProgrammeException ex)when(ex.InnerException==null){return true;}
        catch(InvalidOperationException ex)when(ex.Message.Contains("ffprobe")){return false;}
        throw new Exception("未配置工具，不能把临时故障或旧排片提示当作探测成功");
    }
    var reason=await Busy(refresh:true);
    Check(reason.Contains("复查")&&!reason.Contains("损坏")&&LocalProgrammeQuality.Issue(file)==reason&&
        LocalProgrammeQuality.Issue(snapshot)==reason&&!LocalProgrammeQuality.TryGet(file,out _,out _)&&
        !LocalProgrammeQuality.KnownLow(file)&&await ProbeDeferred(),"临时占用覆盖过时的高清提示，两个入口共用本集退避，不误判为低清或损坏");
    Check(LocalProgrammeQuality.Issue(snapshot with{Bytes=99})==null&&LocalProgrammeQuality.Issue(snapshot)==reason,
        "旧盘点快照不污染当前暂缓");
    try{await LocalProgrammeQuality.ProbeAsync(file,"",new CancellationToken(true));throw new Exception("取消失效");}
    catch(OperationCanceledException){Check(LocalProgrammeQuality.Issue(file)==reason,"主动取消不覆盖已记录的暂缓");}
    clock.Utc=clock.Utc.AddDays(30);
    Check(await ProbeDeferred(),"系统时间快进不能跳过退避");
    clock.Utc=clock.Utc.AddDays(-60);
    clock.Ticks+=cooldown.Ticks-1;
    Check(await ProbeDeferred()&&LocalProgrammeQuality.Issue(snapshot)==reason,"系统时间回退后，单调计时到期前仍暂缓");
    clock.Ticks++;
    Check(LocalProgrammeQuality.Issue(snapshot)==null&&LocalProgrammeQuality.Issue(file)==null&&!await ProbeDeferred(),
        "盘点入口到期解除暂缓，无需改动文件或重启，探测仍需工具");
    await Busy();
    clock.Ticks+=cooldown.Ticks;
    Check(LocalProgrammeQuality.Issue(file)==null&&!await ProbeDeferred(),"路径入口独立清除过期故障");
    await Busy();
    clock.Ticks+=cooldown.Ticks;
    Check(!LocalProgrammeQuality.TryGet(file,out _,out _),"过期绝不等于已核实画幅");
    clock.Ticks-=cooldown.Ticks;
    Check(!await ProbeDeferred(),"画幅查询移除过期记录，计时器回退不能使之复活");
    await Busy();
    clock.Ticks+=cooldown.Ticks;
    Check(!await ProbeDeferred(),"未经过排片刷新时，探测入口也能按期重试");
    await Busy();
    clock.Ticks--;
    Check(!await ProbeDeferred(),"单调计时器异常回退时重新核验，不无限等待");
    await Busy();
    File.WriteAllBytes(file,[1,2,3,4]);
    File.SetLastWriteTimeUtc(file,stamp);
    Check(!await ProbeDeferred()&&LocalProgrammeQuality.Issue(snapshot)==null,"更换原片立即失效旧失败记录");
    Restore();
    await Busy();
    Seed();
    await Busy(refresh:true);
    clock.Ticks+=cooldown.Ticks*10;
    Check(HasHint()&&LocalProgrammeQuality.KnownLow(file)&&LocalProgrammeQuality.Issue(file)==LocalProgrammeQuality.Issue(snapshot),
        "已确认低清覆盖临时失败，后续强制探测遇占用或时钟推进都不清除低清结论");
    Console.WriteLine($"共通过 {count} 项");
}finally{root.Delete(true);}

sealed class ProbeClock:TimeProvider {
    internal DateTimeOffset Utc=DateTimeOffset.UnixEpoch.AddYears(50);
    internal long Ticks;
    public override DateTimeOffset GetUtcNow()=>Utc;
    public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    public override long GetTimestamp()=>Ticks;
}
