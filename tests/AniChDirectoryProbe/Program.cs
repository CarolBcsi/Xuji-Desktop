using System.Net.NetworkInformation;
using Microsoft.Win32;
using Xuji.Core;

const string Title="冷淡的佐藤同学只对我撒娇";
bool durations=args.Length==3&&args[2]=="--durations";
if(args is not [var mode,var dir,..]||!(args.Length==2||durations)||mode is not ("--proxy" or "--wait")||
    Path.GetFileName(RuntimePaths.Data)!="Studio"||!File.Exists(RuntimePaths.Database))return 2;
bool wait=mode=="--wait";
var folder=Path.GetFullPath(dir);
if(!Directory.Exists(folder)||!folder.StartsWith(@"E:\Snow Output\序集桌面版\artifacts\双网实测-",StringComparison.OrdinalIgnoreCase))return 3;
MediaEngine.RejectLinks(folder);
string log=Path.Combine(folder,"AniCh登录核验.txt");
if(File.Exists(log))return 4;
using var deadline=new CancellationTokenSource(TimeSpan.FromHours(5));
var ct=deadline.Token;
void Note(string message){
    if(message.Contains("://")||message.Length>155)message="响应格式异常";
    File.AppendAllText(log,$"{DateTimeOffset.Now:HH:mm:ss} {message}\r\n");
}
bool Ready(){
    using var settings=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")
        ??throw new InvalidOperationException();
    bool proxy=Convert.ToInt32(settings.GetValue("ProxyEnable",0))!=0||!string.IsNullOrWhiteSpace(settings.GetValue("AutoConfigURL") as string);
    var up=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
    bool tunnel=up.Any(n=>n.Name.Contains("FlClash",StringComparison.OrdinalIgnoreCase)||n.Description.Contains("FlClash",StringComparison.OrdinalIgnoreCase));
    return up.Any(n=>n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
        &&(wait?!proxy&&!tunnel:proxy||tunnel);
}
try{
    if(wait){
        Note("等待本机系统代理及虚拟网卡关闭。");
        for(int stable=0;stable<4;){
            if(File.Exists(Path.Combine(folder,"停止本轮.txt"))||File.Exists(Path.Combine(folder,"本轮结束.txt")))return 5;
            stable=Ready()?stable+1:0;
            if(stable<4)await Task.Delay(1800,ct);
        }
    }
    deadline.CancelAfter(TimeSpan.FromSeconds(44));
    using var db=new Store(RuntimePaths.Database);
    if(db.AniChAccount() is not {} saved){Note("未保存登录");return 6;}
    void Check(){
        if(!Ready()||File.Exists(Path.Combine(folder,"停止本轮.txt"))||
            db.AniChAccount()!=saved||db.Control().Intent!="stopped")throw new OperationCanceledException();
    }
    Check();
    Note((wait?"直连":"代理")+" · 正式软件已读取保存登录 · "+saved.Saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    var list=await AniChClient.SearchAsync(Title,saved.Token,ct);
    Check();
    var exact=list.Where(x=>x.Title==Title&&x.Id>0).DistinctBy(x=>x.Id).ToArray();
    Note($"搜索成功 · {list.Length} 条 · 精确同名 {exact.Length} 条");
    if(exact.Length!=1)return 7;
    var episodes=await AniChClient.EpisodesAsync(exact[0].Id,saved.Token,ct);
    Check();
    var unique=episodes.Where(x=>x.Number>0).DistinctBy(x=>x.Number).ToArray();
    Note($"分集成功 · {unique.Length} 集 · 含 E1 {unique.Any(x=>x.Number==1)}");
    if(!unique.Any(x=>x.Number==1))return 8;
    var routes=await AniChClient.VodAsync(exact[0].Id,1,saved.Token,ct);
    Check();
    int playable=0,blocked=0;
    foreach(var route in routes){
        try{
            Store.CheckAniChLine(route);
            if(route.Media!=null&&route.Episode==1)playable++;
        }catch(InvalidDataException){blocked++;}
    }
    Note($"线路返回 {routes.Length} 条 · E1 HTTPS 地址 {playable} 条 · 已屏蔽 {blocked} 条 · "+(durations?"核对公开清单或容器头，不保存视频":"未请求媒体，不改变下载授权"));
    if(durations){
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var target=Path.Combine(folder,"AniCh线路时长.csv");
        using var output=new StreamWriter(new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.Read),
            new System.Text.UTF8Encoding(true)){AutoFlush=true};
        output.WriteLine("上游序号,字幕标记,同集时长秒,结果");
        var lines=AniChLine.ForEpisode(routes,1);
        int measured=0,abnormal=0,done=0;
        var reference=EpisodeDurationConsensus.Evaluate([new("番薯",1420.084911),new("稀饭",1420.044578),
            new("girigiri",1420.097)]);
        await using var watch=new System.Threading.Timer(_=>{
            try{
                if(!Ready()||File.Exists(Path.Combine(folder,"停止本轮.txt"))||
                    File.Exists(Path.Combine(folder,"本轮结束.txt")))deadline.Cancel();
            }catch(Exception){deadline.Cancel();}
        },null,TimeSpan.FromMilliseconds(500),TimeSpan.FromMilliseconds(500));
        await AniChTiming.ReadAsync(lines,result=>{
            Check();
            var route=lines[result.Index];
            string outcome=result.Status;
            if(result.Seconds is double seconds){
                measured++;
                if(reference.Outlier(seconds)){abnormal++;outcome="时长异常，跳过";}
                else outcome="时长一致";
            }
            output.WriteLine(FormattableString.Invariant($"{route.LineIndex},{route.SubtitleLabel()},{result.Seconds:F3},{outcome}"));
            if(++done==1||done%5==0)Note($"进度 {done}/{lines.Length} · 测到时长 {measured} 条");
        },ct);
        Check();
        Note($"线路时长核验结束 · 处理 {done}/{lines.Length} · 可比对 {measured} · 一致 {measured-abnormal} · 异常 {abnormal}");
    }
    return 0;
}catch(Exception ex){
    Note(ex switch{
        OperationCanceledException=>"超时、网络或用户设置变化，停止",
        HttpRequestException h=>"请求失败 · "+h.HttpRequestError,
        InvalidDataException=>"读取失败 · "+ex.Message,
        _=>"未通过 · "+ex.GetType().Name
    });
    return 1;
}finally{
    // Signal termination even for a missing login, refusal, timeout or cancellation.
    var end=Path.Combine(folder,"AniCh检查结束.txt");
    if(!File.Exists(end))File.WriteAllText(end,DateTimeOffset.Now.ToString("O"));
}
