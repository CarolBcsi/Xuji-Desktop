using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;
using Xuji.Desktop;

static partial class DirectTrial {
    const string Title="冷淡的佐藤同学只对我撒娇";
    static readonly string Base=Path.GetFullPath(AppContext.BaseDirectory);
    static readonly bool VodOnly=Environment.GetCommandLineArgs().Contains("--vod-only");
    static readonly bool Focus=Environment.GetCommandLineArgs().Contains("--focus");
    static readonly bool Paired=Environment.GetCommandLineArgs().Contains("--paired");
    static readonly string Home=Path.GetFullPath(Path.Combine(Base,"..",VodOnly||Focus?
        (Environment.GetCommandLineArgs().Contains("--proxy")?"代理":"直连"):"."));
    static readonly string Status=Path.Combine(Home,"状态.txt");
    static readonly string History=Path.Combine(Home,"过程.log");
    static readonly string Cancel=Path.Combine(Home,"停止本轮.txt");
    static readonly string Encoder=Focus?Environment.GetEnvironmentVariable("XUJI_FFMPEG")??Path.Combine(Base,"ffmpeg.exe"):Path.Combine(Base,"ffmpeg.exe");
    static long transferAt;
    static readonly object Gate=new();
    static string phase="等待直连";

    static bool connected=true;
    static string Short(Exception e)=>e switch{
        PlayRateLimitedException rate=>rate.Message,
        OperationCanceledException=>"操作取消或超时",
        HttpRequestException h=>"连接失败 · "+h.HttpRequestError,
        InvalidDataException or TimeoutException or InvalidOperationException when !e.Message.Contains("://")&&e.Message.Length<190=>e.Message,
        _=>e.GetType().Name+" · 未通过"
    };
    static void Log(string message){
        if(message.Contains("://")||message.Length>240)return;
        lock(Gate){
            string line=$"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}   {message}";
            File.AppendAllText(History,line+Environment.NewLine,Encoding.UTF8);
            Render(line);
        }
    }
    static void Render(string line){
        lock(Gate){
            var tmp=Status+".tmp";
            File.WriteAllText(tmp,"序集 · "+phase+"\r\n"+line+"\r\n\r\n"+Summary()+
                "\r\n\r\n公开来源逐站检查，番薯、稀饭整集验片。已保存的结果不会因网络切换丢失。",Encoding.UTF8);
            try{File.Move(tmp,Status,true);}catch(IOException){}
        }
    }
    sealed record Network(bool Proxy,bool Tunnel,bool Internet){
        internal bool Ready=>!Proxy&&!Tunnel&&Internet;
        public override string ToString()=>$"系统代理 {(Proxy?"开":"关")} · FlClash 虚拟网卡 {(Tunnel?"开":"关")} · 网络 {(Internet?"已连接":"未就绪")}";
    }
    static Network State(){
        using var settings=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")
            ??throw new InvalidOperationException("无法读取当前网络设置。");
        bool proxy=Convert.ToInt32(settings.GetValue("ProxyEnable",0))!=0||
            !string.IsNullOrWhiteSpace(settings.GetValue("AutoConfigURL") as string);
        var up=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
        bool tunnel=up.Any(n=>n.Name.Contains("FlClash",StringComparison.OrdinalIgnoreCase)||
            n.Description.Contains("FlClash",StringComparison.OrdinalIgnoreCase));
        return new(proxy,tunnel,up.Any(n=>n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211));
    }
    sealed class Stable {
        int ticks;
        public bool Observe(Network n){ticks=n.Ready?ticks+1:0;return ticks>=4;}
    }
    static async Task<bool> AwaitAniCh(string folder,TimeSpan timeout,CancellationToken ct){
        var marker=Path.Combine(folder,"AniCh检查结束.txt");
        var log=Path.Combine(folder,"AniCh登录核验.txt");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while(!File.Exists(marker)&&elapsed.Elapsed<timeout)
            await Task.Delay(300,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return File.Exists(marker)&&File.Exists(log)&&ReadShared(log).Contains("线路时长核验结束");
    }
    static async Task<bool> TestPair(string folder){
        var target=Directory.CreateDirectory(Path.Combine(folder,"联合检查-"+Guid.NewGuid().ToString("N"))).FullName;
        var marker=Path.Combine(target,"AniCh检查结束.txt");
        var log=Path.Combine(target,"AniCh登录核验.txt");
        var timeout=TimeSpan.FromSeconds(4);
        await File.WriteAllTextAsync(log,"进度 10/54");
        var waiting=AwaitAniCh(target,timeout,default);
        if(waiting.IsCompleted)return false;
        await File.WriteAllTextAsync(log,"线路时长核验结束 · 处理 54/54");
        if(waiting.IsCompleted)return false;
        await File.WriteAllTextAsync(marker,"完成");
        if(!await waiting)return false;
        await File.WriteAllTextAsync(log,"网络或用户设置变化，停止");
        if(await AwaitAniCh(target,timeout,default))return false;
        try{await AwaitAniCh(target,timeout,new CancellationToken(true));return false;}
        catch(OperationCanceledException){return true;}
    }
    [STAThread] static int Main(string[] args){
        if(args is ["--self-test"] or ["--self-test","--focus"]){
            var stable=new Stable();
            var clear=new Network(false,false,true);
            if(stable.Observe(new(true,false,true))||stable.Observe(new(false,true,true))||stable.Observe(clear)||
                stable.Observe(clear)||stable.Observe(new(false,false,false))||stable.Observe(clear)||stable.Observe(clear)||
                stable.Observe(clear)||!stable.Observe(clear)||!EnvironmentCheck.Pair(Encoder))return 3;
            RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(Home,"离线自查")).FullName;
            using var db=new Store(RuntimePaths.Database);
            db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
            var providers=db.SourceProviders();
            if(providers.Length!=23||!providers.Where(p=>p.DownloadAllowed).Select(p=>p.Name).SequenceEqual(["原站 FSDM","xfdmnext"]))return 4;
            if(!TestPair(RuntimePaths.TestDirectory).GetAwaiter().GetResult())return 5;
            File.WriteAllText(Path.Combine(Home,"自检.txt"),"PASS 网络切换判定、媒体工具、独立 23 源目录及 AniCh 联合完成、部分停止、取消区分 · "+State());
            return 0;
        }
        if(args is ["--dry"]){return DryRun().GetAwaiter().GetResult();}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        if(args.Length==0||args is ["--status"] or ["--status","--focus"]){
            app.Startup+=(_,_)=>Show(app);
        }else if(args is ["--wait"] or ["--proxy"] or ["--wait" or "--proxy","--vod-only" or "--focus"] or
            ["--wait" or "--proxy","--focus","--paired"]){
            proxy=args[0]=="--proxy";
            if(VodOnly||Focus)Directory.CreateDirectory(Home);
            if(Focus)Environment.SetEnvironmentVariable("XUJI_PLAY_DEBUG",Path.Combine(Home,"播放诊断"));
            app.Startup+=async (_,_)=>{
                try{await WaitAndCheck();}
                catch(Exception ex){phase="测试结束 · 未完成";Log(Short(ex));}
                finally{app.Shutdown();}
            };
        }else return 2;
        return app.Run();
    }
    static void Show(Application app){
        var area=new StackPanel{Margin=new Thickness(24)};
        var title=new TextBlock{Text="序集 · 全来源测试",FontSize=23,FontWeight=FontWeights.SemiBold,Foreground=Brushes.DarkSlateBlue};
        var text=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=15,LineHeight=25,Margin=new Thickness(0,16,0,14)};
        var stop=new Button{Content="停止本轮测试",Padding=new Thickness(18,7,18,7),HorizontalAlignment=HorizontalAlignment.Left};
        stop.Click+=(_,_)=>{File.WriteAllText(Cancel,"停止");stop.IsEnabled=false;};
        area.Children.Add(title);area.Children.Add(text);area.Children.Add(stop);
        var w=new Window{Title="序集全来源测试 · 关闭窗口不影响后台测试",Width=850,Height=835,MinWidth=530,MinHeight=320,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=new ScrollViewer{Content=area,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        void Update(){
            try{
                string status=File.Exists(Status)?ReadShared(Status):"暂未启动测试";
                string ani=Path.Combine(Home,"AniCh登录核验.txt");
                string extra=File.Exists(ani)?"\n\nAniCh · "+ReadShared(ani).Trim().Split('\n').Last():"";
                text.Text=(status.StartsWith("序集 · 等待直连")?$"{DateTime.Now:HH:mm:ss}   {State()}\n":"")+status+extra;
                stop.IsEnabled=File.Exists(Status)&&!File.Exists(Cancel)&&!status.StartsWith("序集 · 测试结束");
            }catch(IOException){}
        }
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>Update();Update();timer.Start();
        w.Closed+=(_,_)=>{timer.Stop();app.Shutdown();};w.Show();
    }
    static async Task WaitAndCheck(){
        FileStream lease;
        try{lease=new FileStream(Path.Combine(Home,"本轮.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);}
        catch(IOException){return;}
        using var held=lease;
        if(File.Exists(Path.Combine(Home,"本轮结束.txt"))||File.Exists(Cancel))return;
        if(!Home.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase)||!VodOnly&&!EnvironmentCheck.Pair(Encoder))throw new InvalidOperationException("独立目录或工具无效。");
        using var timeout=new CancellationTokenSource(TimeSpan.FromHours(5));
        var ct=timeout.Token;
        var stable=new Stable();
        Network? prior=null;
        while(true){
            if(File.Exists(Cancel))throw new OperationCanceledException();
            var now=State();
            if(!proxy&&now!=prior){Log(now+"。两项都关并稳定约 8 秒后自动开始。");prior=now;}
            if(proxy){if(!OnNetwork())throw new InvalidOperationException("代理未开启");break;}
            if(stable.Observe(now))break;
            await Task.Delay(2500,ct);
        }
        long lastProgress=0;
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        phase=proxy?"正在代理复测":"正在直连复测";
        Log(proxy?"核对本机现有代理。":"检测到系统代理与 FlClash 网卡均已关闭。只执行这一轮。");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(Home,"隔离资料")).FullName;
        SourceNetwork.Mode=proxy?"系统代理":"直连";
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>{
            try{
                if(File.Exists(Cancel)||!OnNetwork()){connected=false;timeout.Cancel();return;}
                long progress=Interlocked.Read(ref transferAt);
                if(progress>lastProgress){
                    lastProgress=progress;
                    timeout.CancelAfter(TimeSpan.FromMinutes(6));
                }
                Render("实时更新 · "+DateTime.Now.ToString("HH:mm:ss")+" · 已运行 "+(int)Elapsed.Elapsed.TotalSeconds+" 秒 · 可以关闭此窗口");
            }catch{connected=false;timeout.Cancel();}
        };
        timer.Start();
        Elapsed.Start();
        try{
            await Task.Run(()=>Collect(false,ct),ct).WaitAsync(ct);
            if(Paired){
                phase="正在核对 AniCh 线路";
                Log("公开来源已测完，正在等待 AniCh 逐线结果，请保持当前网络。");
                if(!await AwaitAniCh(Home,TimeSpan.FromMinutes(6),ct)){
                    phase="测试结束 · AniCh 部分未完成";
                    Log("AniCh 只保留已测线路。请查看具体原因，可以恢复原网络。");
                    return;
                }
                Log("AniCh 线路核验已结束。");
            }
            phase="测试结束";
            Log(proxy?"代理核对结束。":"直连核对已完成，可以恢复代理。");
        }catch(OperationCanceledException){
            phase="测试结束 · 已停止";
            Log(!connected?"线路变动或用户停止，保留此前结果。":"连续六分钟没有传输进度，保留断点。可以恢复代理。");
        }finally{
            timer.Stop();File.WriteAllText(Path.Combine(Home,"本轮结束.txt"),DateTimeOffset.Now.ToString("O"));
        }
    }
    sealed class ProgressReport(Action<string> callback):IProgress<string>{
        public void Report(string msg){if(!msg.Contains("://")&&msg.Length<190)callback(msg);}
    }
    static async Task<string> Primary(SourceProvider provider,SourceCandidate hit,string body,EpisodeLine[] lines,
        Dictionary<(int Line,int Episode),int> slots,Action<string> report,CancellationToken token){
        var source=provider.Id;
        string name=Label(provider);
        var show=hit.Show;
        var pages=new Dictionary<(string,int),string>();
        var backup=new Dictionary<(string,int),string>();
        if(provider.Profile is {} profile){
            _=AnimeFlowProfiles.ReadChapters(profile,hit,body,pages);
            _=AnimeFlowProfiles.ReadChapters(profile,hit,body,backup,true);
        }
        var (detail,work)=Store.PublicDetail(hit);
        var seen=new HashSet<Uri>();
        var reference=EpisodeDurationConsensus.Evaluate([new("FSDM",1420.084911),new("xfdmnext",1420.044578)]);
        var last="没有可选正片";
        // 同集上次 3 线有完整回执；2 线曾中断。先验证已知可用线。
        foreach(var line in lines.OrderByDescending(x=>source=="FSDM"&&x.Name.EndsWith(" 3"))){
            token.ThrowIfCancellationRequested();
            using var lineTimeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            lineTimeout.CancelAfter(TimeSpan.FromSeconds(90));
            var ct=lineTimeout.Token;
            var log=new ProgressReport(message=>{
                if(message.StartsWith("接收 ",StringComparison.Ordinal)){
                    Interlocked.Exchange(ref transferAt,Environment.TickCount64);
                    lineTimeout.CancelAfter(TimeSpan.FromSeconds(125));
                }
                report(message);
            });
            if(!Store.AutomaticEligible(Store.AutomaticEdition(source,EditionTags.Classify(Title,line.Name))))continue;
            try{
                Uri page;
                if(source=="FSDM"){
                    int n=int.Parse(line.Name.Split(' ').Last());
                    page=new Uri(detail,$"/vodplay/{work}-{n}-{slots[(n,1)]}.html");
                }else page=new Uri((seen.Count==0?pages:backup)[(line.Name,1)]);
                if(!seen.Add(page))continue;
                if(!OnNetwork()){token.ThrowIfCancellationRequested();return "网络切换，停止";}
                report(line.Name+" · 播放页解析中");
                var media=await WebViewPlayResolver.ResolveAsync(new(source,show,1,1,page),23,ct);
                PlaybackLineBlocklist.CheckCapture(page,media);
                report(line.Name+" · 已获得媒体，读取时长");
                HlsDownload.CheckAddress(media.Url);
                var secs=await MediaDurationProbe.GetAsync(media,ct);
                report(line.Name+" · "+(secs==null?"时长待整集核对":$"{secs:F2} 秒")+" · 开始下载");
                if(secs is double measured&&reference.Outlier(measured)){
                    last=$"{line.Name} · 时长 {measured:F3} 秒异常，跳过";report(last);continue;
                }
                var folder=Path.Combine(Focus?Path.GetDirectoryName(Home)!:Home,"接收缓存",source);
                lineTimeout.CancelAfter(TimeSpan.FromSeconds(125));
                var file=await DirectMedia.DownloadAsync(media,folder,Encoder,log,ct,()=>ct.ThrowIfCancellationRequested());
                var probe=await new MediaEngine(Encoder,Path.Combine(Path.GetDirectoryName(Encoder)!,"ffprobe.exe")).Probe(file,ct);
                if(!probe.Audio||probe.Height<480||probe.Duration<1||reference.Outlier(probe.Duration)){
                    last=line.Name+" · 整片轨道或时长待核";report(last);continue;
                }
                var saved=Path.Combine(@"E:\Snow Output\下载\.序集验片",new DirectoryInfo(Home).Name,name,Title);
                MediaEngine.RejectLinks(saved);Directory.CreateDirectory(saved);ShelfFiles.Folder(saved);
                string target=Path.Combine(saved,"《"+Title+"》第1集.mp4");
                File.Move(file,target,false);
                return $"{line.Name} · 整集通过 · {probe.Width}×{probe.Height} · {probe.Duration:F3} 秒 · {new FileInfo(target).Length} 字节 · {target}";
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){
                last=line.Name+" · 解析超时或下载长时间无进度，已保留断点";report(last);
            }catch(Exception e)when(!token.IsCancellationRequested&&e is IOException or InvalidDataException or InvalidOperationException or HttpRequestException or TimeoutException){
                last=line.Name+" · "+Short(e);report(last);
                if(e is PlayRateLimitedException||new[]{"验证","拒绝","限流","HTTP 401","HTTP 403","HTTP 407","HTTP 412","HTTP 451","HTTP 429","HTTP 456"}.Any(last.Contains))return last;
            }
        }
        return last;
    }
}
