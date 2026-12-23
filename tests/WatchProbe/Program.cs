using Xuji.Core;
using System.Net;

bool recheck=args.Length==3&&args[1]=="--recheck";
var dir=recheck?Path.Combine(Path.GetTempPath(),args[2]):Directory.CreateTempSubdirectory("Xuji-WatchProbe-").FullName;
if(recheck){
    if(!System.Text.RegularExpressions.Regex.IsMatch(args[2],@"\AXuji-WatchProbe-[a-z0-9]{8}\.[a-z0-9]{3}\z")||
       !File.Exists(Path.Combine(dir,"offline.db"))||!Directory.Exists(Path.Combine(dir,"watch-downloads","BGM634708-S1-E3")))
        throw new ArgumentException("仅允许复核临时实网演练目录");
    MediaEngine.RejectLinks(Path.Combine(dir,"offline.db"));
}
RuntimePaths.TestDirectory=dir;
Console.WriteLine(dir);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--giri")?30:5));
var ct=timeout.Token;
var ffmpeg=Path.GetFullPath(args[0]);
if(args is [_, "--tail-library",var library]){
    var source=Path.GetFullPath(library);
    var test=Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(source)!,".序集验片")).FullName,Guid.NewGuid().ToString("N"));
    var paths=new MediaFolders(source,test);
    using var store=new Store(RuntimePaths.Database);
    MediaLibraryPaths.Save(store,MediaLibraryPaths.ReadForEdit(),paths);
    var first=await AutomaticTail.SelectAsync("",[],ffmpeg,ct);
    var second=await AutomaticTail.SelectAsync("",[],ffmpeg,ct);
    Check(first==second&&File.Exists(first.Path)&&Path.GetDirectoryName(first.Path)==Path.Combine(test,".序集工作区","automatic-tail")&&
        !Directory.Exists(Path.Combine(dir,"automatic-tail")),"片尾初次核验及复用均在已选出片盘，未写入应用资料目录");
    return;
}
Console.WriteLine("local: "+TrackedLocalFiles.Locate()+" tail: "+AutomaticTail.Available());
if(recheck){
    using var store=new Store(RuntimePaths.Database);
    var actualJob=store.Intakes().Single();
    var ending=await AutomaticTail.SelectAsync("",[],ffmpeg,ct);
    Check(ending.Path==actualJob.Tail&&actualJob.State=="ready"&&!actualJob.Bind,"接收与片尾副本复核");
    var item=store.FirstSeasonItem(actualJob.Show,12345,ct);
    Check(item?.Fresh is {Subject:634708,Season:1} proof&&item.Episode==3&&proof.Verify(ct),"无合集首稿成片复核");
    Console.WriteLine($"{item!.Title} · {item.Fresh!.Caption}");
    return;
}
if(args.Length==2&&args[1]=="--tail"){
    var first=await AutomaticTail.SelectAsync("",[],ffmpeg,ct);
    var second=await AutomaticTail.SelectAsync("",[],ffmpeg,ct);
    Check(first==second&&File.Exists(second.Path)&&Path.GetDirectoryName(second.Path)==Path.Combine(dir,"automatic-tail"),"隔离片尾首次复制和再次复核");
    return;
}
if(args.Length==2&&args[1]=="--providers"){
    using var snapshot=new Store(RuntimePaths.Database);
    snapshot.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
    foreach(var p in snapshot.SourceProviders())Console.WriteLine($"{p.Name} {p.Id} download={p.DownloadAllowed} play={Store.SupportsPlayPage(p.Id)}");
    return;
}
if(args.Length==2&&args[1] is "--metadata" or "--rice" or "--giri"){
    using var store=new Store(RuntimePaths.Database);
    var item=new BangumiEntry(634708,"塩対応の佐藤さんが俺にだけ甘い","冷淡的佐藤同学只对我撒娇",2,2026);
    store.SaveBangumiCalendar([item]);
    var id=store.TrackBangumi(item);
    store.SetPermission(id,"download",true);
    if(args[1]=="--giri"){
        store.ConfigureEncoder(ffmpeg);
        string provider=store.SourceProviders().Single(p=>p.Name=="girigiri愛動漫").Id;
        store.SetSourceDownload(provider,true);
        store.PinSource(id,1,provider);
    }
    if(args[1]=="--rice"){
        store.EnableSource("FSDM",false);
        SourceNetwork.Mode="直连";
    }
    store.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    store.StartDrill();
    using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(110));
    try{
        await OnlineWatchLoop.RunAsync(RuntimePaths.Database,new Progress<string>(message=>{
            Console.WriteLine(message);
            if(message.Contains("下次"))wait.Cancel();
        }),wait.Token,true);
    }catch(OperationCanceledException)when(wait.IsCancellationRequested){}
    Console.WriteLine("bindings "+store.SourceCandidates(id,1).Length+" routes "+store.SourceRoutes(id,1).Length);
    foreach(var source in store.SourceCandidates(id,1))Console.WriteLine(source.Provider+" "+source.Binding+" "+source.Verdict);
    foreach(var row in store.TrackingComparison(TrackedLocalFiles.Locate()))Console.WriteLine(row);
    if(args[1]=="--giri"){
        using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(25));
        var token=budget.Token;
        Task<string> Fetch()=>store.WatchDownloadAsync("",(_,_)=>throw new Exception("不应使用播放页"),token);
        bool existing=store.SourceRoutes(id,1).Length!=0&&store.TrackingComparison(TrackedLocalFiles.Locate()).Single().Status=="可核来源未见缺集";
        Console.WriteLine(await Fetch());
        if(existing){
            Check(store.WatchCounts()[id].Received==0,"本机已齐，未重复接收");
            store.Stop();
            return;
        }
        Check(store.WatchCounts()[id].Received==1&&store.Intakes().Count==0,"实网正片下载");
        store.Stop();
        store.SetPermission(id,"upload",true);
        store.StartDrill();
        Console.WriteLine(await Fetch());
        Check(store.Intakes().Count==1,"实网本地接力");
        Check(await store.ProcessIntake(token,store.Control().Generation),"实网素材接收");
        Check(await RenderQueueRunner.RunOne(RuntimePaths.Database,token,store.Control().Generation),"实网出片");
        var output=store.RenderJobs().Single();
        Console.WriteLine(output.State+" "+output.Output+" "+output.Error);
        Check(store.FirstSeasonItem(id,12345,token)!=null,"无合集首稿候选已核实");
    }
    store.Stop();
    Console.WriteLine("Tail copy verified: "+(await AutomaticTail.SelectAsync("",[],ffmpeg,ct)).Path);
    return;
}
void Check(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
async Task<string> Clip(string file,int hz){
    var name=Path.Combine(Directory.CreateDirectory(Path.Combine(dir,"media")).FullName,file+".mp4");
    await MediaEngine.Run(ffmpeg,["-v","error","-n","-f","lavfi","-i","testsrc2=size=1280x720:rate=25","-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","6","-pix_fmt","yuv420p","-c:v","libx264","-preset","ultrafast","-c:a","aac",name],ct);
    return name;
}
var primary=await Clip("test",440);
var tail=await Clip("tail",620);
var path=RuntimePaths.Database;
bool held=args.Length==2&&args[1]=="--hold";
bool fallback=held||args.Length==2&&args[1]=="--fallback";
int expected=fallback&&!held?3:2;
using var db=new Store(path);
var entry=new BangumiEntry(123456,"星港","星港",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
db.ConfigureEncoder(ffmpeg);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.SetPermission(show,"download",true);
var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
const string nested="""{"id":35,"title":"星港","sources":[{"name":"简中","episodes":[{"title":"第2话","id":58}]}]}""";
if(!fallback)db.EnableSource(rice,false);
db.StartDrill();
var week=string.Concat(Enumerable.Repeat("""<div class="module-main tab-list"><a href="/voddetail/Guard36.html" title="星港">星港</a></div>""",7));
await db.BindWatchSources(show,1,ct.ThrowIfCancellationRequested,null,ct,
    key=>new Fixture(key=="FSDM"?week:"""[{"title":"星港","id":35}]""",null));
Check(db.SourceCandidates(show,1).Count(h=>h.Bound&&h.Verdict=="精确")== (fallback?2:1),"自动建源只绑定唯一精确匹配");
var hit=db.SourceCandidates(show,1).Single(h=>h.Source=="FSDM");
const string page="""<html><body><h1>星港</h1><a href="/vodplay/Guard36-1-9.html">第2话</a><a href="/vodplay/Guard36-2-5.html">第2话</a></body></html>""";
await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Fixture(page,null),ct,db.Control().Generation);
if(fallback)await db.RefreshOnlineEpisodesCoreAsync(db.SourceCandidates(show,1).Single(x=>x.Source==rice),true,new Fixture(nested,null),ct,db.Control().Generation);
var route=db.SourceOptions(show,1).Single(x=>x.Source==(fallback?rice:"FSDM"));
Check(route.Episode==2,"准确集号");
int calls=0;
Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken token){
    if(calls==0){
        Check(request.Page.AbsolutePath=="/vodplay/Guard36-1-9.html","首选播放位置");
        calls++;
        if(held)throw new InvalidDataException("站点要求验证");
        throw new IOException("模拟线路中断");
    }
    if(calls==1&&!held){
        Check(request.Page.AbsolutePath=="/vodplay/Guard36-2-5.html","同集切换线路并使用实际位置");
        if(fallback){calls++;throw new TimeoutException("模拟线路超时");}
    }else Check(request.Source==rice&&request.Page.AbsolutePath=="/anime/35/play/58","切换已绑定稀饭并使用详情接口的集号");
    calls++;
    return Task.FromResult(new PlayMedia(new Uri("https://example.com/episode.mp4"),"GET"));
}
Task<string> Tick()=>db.WatchDownloadCore(tail,Resolve,ct,()=>new Fixture(page,primary),(url,_)=>Task.FromResult(url.Host=="www.fsdm03.com"?page:nested));
void Date(string date)=>db.SaveProof(db.Shows().Single(),1,entry.Id,[new(2,2,date)],
    db.SourceOptions(show,1).Select(x=>new SourceCheck(x.Provider,"匹配","完成",1){Numbers=[2],Selected=[2],ExactTitle=x.Title,Line=x.Line}).ToArray());
Date("2099-01-01");
Console.WriteLine(await Tick());Check(calls==0,"未播集不取");
Date("2025-01-01");
Console.WriteLine(await Tick());Check(calls==expected&&db.Intakes().Count==0,"仅追踪下载不出片");
if(held)Check(db.OnlineWatchHolds().Contains("www.fsdm03.com"),"验证站点暂停，未重试同站线路");
Check(db.WatchCounts()[show].Received==1,"下载凭据反映在追踪进度");
Check(db.DeskJournal(show,1,2).Any(r=>r.Stage=="日历下载"),"逐集进度展示已下载");
db.Stop();
db.SetPermission(show,"upload",true);
db.StartDrill();
Console.WriteLine(await Tick());
Check(calls==expected&&db.Intakes().Count==1,"重新开启后三开接力且不重复下载");
var job=db.Intakes().Single();
Check(db.Shows().Single().Season==""&&!job.Bind,"未建合集可接力，模拟投稿关闭");
Console.WriteLine(db.IntakeReason(job.Id));
Check(await db.ProcessIntake(ct,db.Control().Generation),"Worker 接收");
job=db.Intakes().Single();
Console.WriteLine(job.Error);
Check(job.State=="ready"&&db.WatchPlayVerified(job,route,entry.Id),"本地来源可复核");
Check(await RenderQueueRunner.RunOne(path,ct,db.Control().Generation),"Worker 出片");
var render=db.RenderJobs().Single();
Console.WriteLine(render.Error);
Check(render.State=="completed"&&new FileInfo(job.Output).Length>1048576,"成片落地");
Check(db.FirstSeasonItem(show,12345,ct)?.Episode==2,"无合集首稿候选通过成片复核");
Check((await Tick()).Length>0&&calls==expected&&db.Intakes().Count==1,"同集防重");
db.Stop();
db.SetSourceDownload(route.Source,false);
Check(db.FirstSeasonItem(show,12345,ct)==null,"撤销来源授权后不能投稿");
var root=Directory.CreateDirectory(Path.Combine(dir,"下载")).FullName;
var folder=Directory.CreateDirectory(Path.Combine(root,"星港")).FullName;
foreach(string tag in new[]{"第1话","第2话 预告","第3话.part","第4话 拼接","第5话 补档"}){
    using var output=File.Create(Path.Combine(folder,"《星港》"+tag+".mp4"));output.SetLength(1500000);
}
Check(TrackedLocalFiles.Scan(root,db.Shows().ToArray(),ct)[show].SequenceEqual([1]),"下载目录盘点只接受正片候选");
sealed class Fixture(string html,string? media):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
        HttpContent content=media==null?new StringContent(html):new ByteArrayContent(File.ReadAllBytes(media));
        content.Headers.ContentType=new(media!=null?"video/mp4":html.StartsWith("<")?"text/html":"application/json");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=r,Content=content});
    }
}
