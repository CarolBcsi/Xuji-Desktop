using Xuji.Core;
using System.Diagnostics;
if(args.Contains("--translation-live")){
    using var document=System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync("artifacts/bgm-episode-probe.json"));
    var input=BangumiSynopsis.EpisodeInput(document.RootElement,true);
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var elapsed=Stopwatch.StartNew();
    var translated=await ChineseMachineTranslation.TranslateAsync(input.Foreign,deadline.Token);
    Console.WriteLine($"TRANSLATE source={input.Foreign.Length} Chinese={translated.Length} seconds={elapsed.Elapsed.TotalSeconds:F2} configured={ChineseMachineTranslation.HasConfiguredService}");
    Console.WriteLine(translated.Length>0?translated:"本轮未取得译文");
    return;
}
if(args.Contains("--cache-check")){
    var previous=RuntimePaths.TestDirectory;
    var root=Path.Combine(Directory.GetParent(Directory.GetCurrentDirectory())!.FullName,".xuji-synopsis-cache-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);RuntimePaths.TestDirectory=root;
    try{
        var capture=System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync("artifacts/bgm-episodes-probe.json"));
        using(capture)
        using(var http=new HttpClient(new CapturedEpisode(capture.RootElement.Clone()))){
            var text=await TrackingCalendar.Synopsis(http,622288,11,default,(_,_)=>throw new Exception("已有中文不应调用翻译"));
            if(!text.Contains("安子")||text.Contains("コミチア"))throw new Exception("中文剧情未被正确提取");
            var start=Stopwatch.StartNew();
            var cached=await BangumiSynopsis.LookupAsync(622288,11,default);
            if(cached!=text||start.ElapsedMilliseconds>1000)throw new Exception("中文缓存没有及时复用");
            Console.WriteLine($"PASS 实际公开响应包含中文 {text.Length} 字，缓存命中 {start.ElapsedMilliseconds}ms，无需登录和翻译");
        }
        var page=System.Text.Json.JsonSerializer.SerializeToElement(new{offset=0,total=1,data=new[]{new{id=999,subject_id=101,type=0,sort=1,ep=1,desc="妹のために戦う。"}}});
        using(var http=new HttpClient(new CapturedEpisode(page))){
            try{await TrackingCalendar.Synopsis(http,101,1,default,(_,_)=>Task.FromResult(""));throw new Exception("机翻失败被视为中文");}
            catch(EpisodeSynopsisException){}
        }
        var source=await PlotTranslationCache.ReadEpisodeAsync(101,1,(_,_)=>Task.FromResult("为妹妹而战。"),default);
        if(source!="为妹妹而战。")throw new Exception("机翻失败丢失了已核验原文");
        Console.WriteLine("PASS 翻译失败保留已核验单集原文，恢复后只翻译，不重读 Bangumi");
    }finally{RuntimePaths.TestDirectory=previous;}
    return;
}
if(args.Contains("--network")){
    using var events=new NetworkEvents();
    var uri=new Uri("https://api.bgm.tv/v0/episodes?subject_id=622288&type=0&limit=100");
    Console.WriteLine($"DefaultProxy bypass={System.Net.Http.HttpClient.DefaultProxy.IsBypassed(uri)}");
    foreach(var name in new[]{"HTTPS_PROXY","HTTP_PROXY","ALL_PROXY","NO_PROXY"})Console.WriteLine($"{name} configured={!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))}");
    await Task.WhenAll(new[]{true,false}.Select(async proxy=>{
        using var handler=new SocketsHttpHandler{UseProxy=proxy,UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=System.Net.DecompressionMethods.All,ConnectTimeout=TimeSpan.FromSeconds(4)};
        using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(7)};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("XujiStudio/XujiDesktop (0.55.46; Windows)");
        var elapsed=Stopwatch.StartNew();
        try{using var reply=await http.GetAsync(uri);var body=await reply.Content.ReadAsStringAsync();Console.WriteLine($".NET proxy={proxy} HTTP={(int)reply.StatusCode} seconds={elapsed.Elapsed.TotalSeconds:F2} bytes={body.Length}");}
        catch(Exception ex){Console.WriteLine($".NET proxy={proxy} seconds={elapsed.Elapsed.TotalSeconds:F2} error={ex.GetType().Name} inner={ex.InnerException?.GetType().Name}");}
    }));
    return;
}
if(args.Contains("--stall")){await Task.Delay(10000);return;}
if(args.Contains("--advance")){
    for(int i=0;i<12;i++){Console.WriteLine($"out_time_us={i*1000000}");Console.WriteLine("progress=continue");await Task.Delay(40);}
    return;
}
if(args.Contains("--live")){
    var elapsed=Stopwatch.StartNew();
    var live=await BangumiSynopsis.UploadEpisodeAsync(622288,11,BangumiSynopsis.LookupAsync,default);
    Console.WriteLine($"LIVE {elapsed.Elapsed.TotalSeconds:F2}s · {live.Note} · 中文 {live.Text.Length} 字");
    if(elapsed.Elapsed>TimeSpan.FromSeconds(8))throw new Exception("超过简介等待预算");
    return;
}
static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
var watch=Stopwatch.StartNew();
bool cancelled=false;
var slow=await BangumiSynopsis.UploadEpisodeAsync(101,1,async(_,_,ct)=>{
    try{await Task.Delay(10000,ct);return "不应返回。";}finally{cancelled=ct.IsCancellationRequested;}
},CancellationToken.None,TimeSpan.FromMilliseconds(80));
Check(slow.Text==""&&slow.Note.Contains("超时")&&watch.ElapsedMilliseconds<1500&&cancelled,"慢接口及时取消，简介留空，不阻止投稿");
var chinese=await BangumiSynopsis.UploadEpisodeAsync(101,1,(_,_,_)=>Task.FromResult("他为了保护妹妹继续战斗。"),default);
Check(chinese.Text=="他为了保护妹妹继续战斗。","已有中文正常保留");
var failure=await BangumiSynopsis.UploadEpisodeAsync(101,1,(_,_,_)=>throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Translation),default);
Check(failure.Text==""&&failure.Note.Contains("中文"),"翻译失败仅留空，不跳过本集");
var foreign=await BangumiSynopsis.UploadEpisodeAsync(101,1,(_,_,_)=>Task.FromResult("妹のために戦う。"),default);
Check(foreign.Text=="","未验证的外文不能进入投稿简介");
using var stop=new CancellationTokenSource();stop.Cancel();
try{await BangumiSynopsis.UploadEpisodeAsync(101,1,(_,_,_)=>Task.FromResult(""),stop.Token);throw new Exception("忽略用户停止");}
catch(OperationCanceledException){Check(true,"用户停止仍取消投稿");}
var none=await BangumiSynopsis.UploadEpisodeAsync(101,1,null,default);
Check(none.Text==""&&none.Note.Contains("留空"),"没有简介可直接留空");
var executable=Environment.ProcessPath!;
try{
    await MediaEngine.RunProcess(executable,["--stall"],default,new EncodeProgress(null,"test",20),TimeSpan.FromMilliseconds(300));
    throw new Exception("卡死媒体进程没有中止");
}catch(TimeoutException){Check(true,"无媒体进度时终止子进程");}
await MediaEngine.RunProcess(executable,["--advance"],default,new EncodeProgress(null,"test",20),TimeSpan.FromMilliseconds(300));
Check(true,"持续有进度允许总耗时超过空闲上限");

sealed class NetworkEvents:System.Diagnostics.Tracing.EventListener {
    protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source){
        if(source.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Security")
            EnableEvents(source,System.Diagnostics.Tracing.EventLevel.Informational);
    }
    protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)=>
        Console.WriteLine($"NET {DateTime.UtcNow:HH:mm:ss.fff} {e.EventSource.Name} {e.EventName}");
}
sealed class CapturedEpisode(System.Text.Json.JsonElement body):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){RequestMessage=request,
            Content=new StringContent(body.GetRawText(),System.Text.Encoding.UTF8,"application/json")});
}
