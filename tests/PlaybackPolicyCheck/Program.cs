using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;
using Policy=Xuji.Core.PlaybackLineBlocklist;

var root=Directory.CreateTempSubdirectory("Xuji-PlaybackPolicy-").FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"Data")).FullName;
using var db=new Store(RuntimePaths.Database);
var mx=Store.FlowId("MX动漫");
int count=0;
void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
async Task Denied(Func<Task> call,string label,string text="黑名单"){
    try{await call();}
    catch(Exception e)when(e is InvalidOperationException or InvalidDataException && e.Message.Contains(text)){
        Check(true,label);return;
    }
    throw new Exception("未拦截 "+label);
}
Task Reject(Action call,string label,string text="黑名单")=>Denied(()=>{call();return Task.CompletedTask;},label,text);
const string host="https://www.880nnn.com";
Uri Page(int work,int sid)=>new($"{host}/play/{work}-{sid}-1/");
SourceCandidate Hit(int work,string title)=>new("test",1,mx,"MX动漫",title,$"{host}/detail/{work}/","精确",true);
var works=new[]{(20340,3,"小狸猫与小狐狸"),(20380,1,"冷淡的佐藤同学只对我撒娇"),(20513,2,"决斗大师LOST～断罪的少年～")};
foreach(var (work,sid,title) in works){
    var page=Page(work,sid);
    Check(Policy.Listed(page)&&Policy.Listed(new Uri($"https://www.dcc3.com/play/{work}-{sid}-19.html?t=1")),$"{title} {work}-{sid} 双域名");
    foreach(var media in new[]{new PlayMedia(new Uri("https://media.example.org/a.mp4"),"GET",Page:page),
        new PlayMedia(page,"GET"),new PlayMedia(new Uri("https://media.example.org/a.m3u8"),"POST","#EXTM3U",page)})
        await Denied(()=>DirectMedia.DownloadAsync(media,root,"",null,default,transport:()=>throw new Exception("不应创建媒体传输")),work+" 直存 "+media.Method);
}
Check(Policy.Listed(mx," 高　清線路（１２話）")&&!Policy.Listed(mx,"超高清")&&!Policy.Listed("FSDM","高清")&&
    !Policy.Listed(new Uri("https://example.org/play/20340-3-1/")),"同名按源隔离，兼容宽字符和集数");
Check(Policy.Listed(mx,"高清简中")&&Policy.Listed(mx,"高清線路（１２話）繁中")&&Policy.Listed(mx,"高清 简繁")&&
    !Policy.Listed(mx,"超高清简中")&&!Policy.Listed(mx,"高清备用简中")&&!Policy.Listed("FSDM","高清简中"),
    "MX 高清整线屏蔽覆盖字幕后缀，不连带其他站或其他线路");
Check(Policy.Listed(Page(20380,3))&&Policy.Listed(Page(20340,1))&&Policy.Listed(mx,"非凡線路（１１話）")&&
    Policy.Listed(mx,"非凡简中")&&!Policy.Listed(mx,"非凡之外")&&!Policy.Listed("FSDM","非凡"),"已证实广告的非凡及同线字幕别名");
Check(!Policy.Listed(Page(20380,2))&&!Policy.Listed(Page(20513,1)),"不同作品同编号不连带封禁");
var originalPage=Page(20340,4);
foreach(var (provider,line,alias,blockedUrl,other) in new[]{
    ("AGE动漫","非凡","非 凡","https://www.agedm.io/play/20260287/2/1","https://www.agedm.io/play/20260287/3/1"),
    ("Fantuan","线路二","線路２","https://acgfta.com/anime/12915/play/2/1","https://acgfta.com/anime/12915/play/10/1"),
    ("动漫巴士","线路1","线路一","https://dmbus.cc/p/6313-1-1.html","https://dmbus.cc/p/6313-2-1.html"),
    ("动漫共和国(应该只是个蹭热度的网站)","备用线","備用線","https://dmghg1.com/index.php/vod/play/id/135979/sid/2/nid/1.html",
        "https://dmghg1.com/index.php/vod/play/id/135979/sid/1/nid/1.html")}){
    var id=Store.FlowId(provider);
    Check(Policy.Listed(id,line)&&Policy.Listed(id,alias)&&!Policy.Listed("FSDM",line),provider+" 同源别名和跨源隔离");
    Check(Policy.Listed(new Uri(blockedUrl))&&!Policy.Listed(new Uri(other))&&
        !Policy.NavigationAllowed(new Uri(other),new Uri(blockedUrl)),provider+" 原始链接与跳转均排除，其他线路保留");
}
Check(Policy.NavigationAllowed(originalPage,originalPage)&&Policy.NavigationAllowed(originalPage,new Uri("https://player.example.org/embed.html")),
    "允许原页面及播放器内部嵌套");
Check(!Policy.NavigationAllowed(originalPage,Page(20380,3))&&!Policy.NavigationAllowed(originalPage,Page(20340,2))&&
    !Policy.NavigationAllowed(originalPage,new Uri(host+"/play/20340-4-2/")),"顶层跳转不能偷偷改变番剧、线路或集号");
await Reject(()=>Policy.CheckCapture(originalPage,new PlayMedia(new Uri("https://video.example.org/part.mp4"),"GET",Page:Page(20340,2))),
    "媒体回执与请求线路不一致","切换");
await Reject(()=>Policy.CheckCapture(originalPage,new PlayMedia(new Uri("https://video.example.org/part.mp4"),"GET",Page:Page(20340,3))),
    "媒体来源页为已封禁线路");
string Html(int work,params (string Label,int Sid)[] lines)=>
    "<html><head><title>星港</title></head><body><h1>星港</h1><div class='playlist'><div>播放列表</div><div>"+
    string.Concat(lines.Select(x=>$"<a>{x.Label}</a>"))+"</div><div class='row'>"+
    string.Concat(lines.Select(x=>$"<ul><li><a href='/play/{work}-{x.Sid}-1/'>第1集</a></li></ul>"))+"</div></div></body></html>";
var hit=Hit(20380,"星港");
var body=Html(20380,("高清",1),("非凡",3),("量子",2));
var links=new Dictionary<(string,int),string>();
Check(Store.FlowChapters(hit,body,links).Single().Name=="量子"&&links.Single().Value=="/play/20380-2-1/","过滤高清及非凡后保留量子实际分集链接");
Check(Store.FlowChapters(hit,body.Replace("高清","改名").Replace("非凡","改名2"),null).Single().Name=="量子","已知编号改名仍阻止");
await Reject(()=>Store.FlowChapters(hit,Html(20380,("高清",1))),"仅有被禁线路时停止");
Check(Store.FlowChapters(Hit(99999,"星港"),Html(99999,("高清",9),("非凡",8),("量子",3))).Single().Name=="量子"&&
    Policy.Listed(Page(99999,9))&&Policy.Listed(Page(99999,8))&&!Policy.Listed(Page(99999,3)),"新作品详情识别线路实际编号");
var entry=new BangumiEntry(123456,"星港","星港",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
db.EnableSource(mx,true);
hit=hit with{Show=show};
var search=$"<div class='search container'><ul><li><h3><a href='{hit.Link}'>星港</a></h3></li></ul></div>";
var input=Directory.CreateDirectory(Path.Combine(root,"fixtures")).FullName;
var file=Path.Combine(input,"pack.json");
File.WriteAllText(Path.Combine(input,"search.html"),search);
var pack=new EpisodePack(mx,hit.Link,hit.Title,1,[new("高清",[1]),new("非凡",[1]),new("量子",[1])]);
var json=JsonSerializer.Serialize(pack,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
File.WriteAllText(file,json);
Check(EpisodePack.Parse(json).Lines.Single().Name=="量子","旧快照解析过滤");
await Reject(()=>pack.Select(hit,"高清",0),"旧快照对象直接重选被拒");
string Plan(string line){
    // Fixtures must never match the E*.json receipt pattern on Windows.
    var path=Path.Combine(input,"plan-"+Guid.NewGuid()+".json");
    new SweepManifest(1,entry.Id,1,[new(mx,"search.html","pack.json",line,0)]).SaveNew(path);
    return path;
}
var blocked=Plan("高清");
var preview=db.PreviewSweep(show,1,blocked);
Check(preview.Rows.Single().Candidates==1&&preview.Routes.Length==0&&preview.Rows.Single().Episodes.Length==0,"联搜指定黑名单只留候选");
Check(db.PreviewSweep(show,1,Plan("")).Routes.Single().Line=="量子","联搜自动选剩余唯一线路");
var rules=Policy.Read();
var specific=new PlaybackLineRule(mx,"高清简中","人工单独记录");
Policy.Save(rules,[..rules,specific]);
Check(Policy.Read().SequenceEqual([..rules,specific]),"旧版整线规则和手动细分规则并存可读写");
Policy.Save([..rules,specific],[specific]);
Check(Policy.Listed(mx,"高清简中")&&!Policy.Listed(mx,"高清繁中")&&!Policy.Listed(mx,"高清"),
    "移除整线规则后只按保留的细分规则筛选");
Policy.Save([specific],[]);
Check(Policy.Read().Length==0&&!Policy.Listed(Page(20380,1)),"隔离库禁用默认规则后重新读回");
await Reject(()=>Policy.Save(rules,rules),"旧窗口保存冲突","另一窗口");
var approved=db.PreviewSweep(show,1,blocked);
Check(approved.CanApply&&approved.Routes.Single().Line=="高清","构造旧映射");
db.ApplySweep(approved);
hit=db.SourceCandidates(show,1).Single(x=>x.Bound);
var route=db.SourceRoutes(show,1).Single();
var stamp=Store.PackDigest(db.PreviewPack(hit,file,"高清",0));
Policy.Save([],rules);
Check(Policy.Read().SequenceEqual(rules)&&Policy.Listed(Page(20380,1)),"恢复默认规则并读回");
Check(!db.SourceRoutes(show,1).Any()&&!db.SourceOptions(show,1).Any(),"旧映射从手动和自动来源消失");
await Reject(()=>db.ApplyPack(hit,file,"高清",0,stamp),"旧预览不能重映射");
await Denied(()=>db.ResolvePlayPageAsync(route,default,(_,_)=>throw new Exception("不应解析旧线路")),"旧缓存播放解析");
var dummy=new PlayMedia(new Uri("https://media.example.org/fake.mp4"),"GET");
await Denied(()=>db.SavePlayAsync(route,dummy,root,null,default),"手动保存旧缓存");
await Denied(()=>db.ReceivePlayAsync(route,dummy,null,default),"手动接收旧缓存");
await Denied(()=>db.RefreshOnlineEpisodesCoreAsync(hit,false,new Detail(hit.Link,body)),"未授权详情零请求","尚未同意");
var autoBody=Html(20380,("高清",1),("非凡简中",3),("量子简中",2),("ikun简中",4));
db.SetPermission(show,"download",true);
db.SetSourceDownload(mx,true);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.StartDrill();
try{
    await Reject(()=>Policy.Save(rules,[]),"运行中禁止编辑","停止");
    await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Detail(hit.Link,autoBody),default,db.Control().Generation);
    var fresh=db.SourceRoutes(show,1).Single();
    Check(fresh.Revision!=route.Revision&&fresh.Line!="高清","自动刷新替换旧映射");
    var alternatives=new List<(string Line,Uri Page)>();
    var resolve=typeof(Store).GetMethod("ResolveBoundPage",BindingFlags.Instance|BindingFlags.NonPublic)!;
    Func<Uri,CancellationToken,Task<string>> reader=(u,_)=>u.AbsoluteUri==hit.Link?Task.FromResult(autoBody):throw new Exception("只读模拟详情");
    await (Task<Uri>)resolve.Invoke(db,[fresh,CancellationToken.None,reader,alternatives,false])!;
    Check(alternatives.Count==2&&alternatives.Select(x=>x.Page).ToHashSet().SetEquals([Page(20380,4),Page(20380,2)]),"实际自动选线与备用列表均排除高清和非凡");
}finally{db.Stop();}
Policy.Save(rules,[..rules,new(mx,"量子简中","临时排除")]);
Check(Policy.Read().Length==rules.Length+1&&Policy.Listed(mx,"量子简中")&&!Policy.Listed("FSDM","量子简中"),"新增规则持久化且隔离来源");
Policy.Save(Policy.Read(),rules);
if(args.Contains("--manual")){
    var current=db.SourceRoutes(show,1).Single();
    using var edit=new Store(RuntimePaths.Database);
    var encoder=Path.Combine(root,"ffmpeg.exe");
    File.WriteAllBytes(encoder,[]);
    File.WriteAllBytes(Path.Combine(root,"ffprobe.exe"),[]);
    db.ConfigureEncoder(encoder);
    string folder=Directory.CreateDirectory(Path.Combine(root,"saved")).FullName;
    var manifest=new PlayMedia(new Uri("https://media.example.org/episode.m3u8"),"GET");
    int requests=0;
    Func<HttpMessageHandler> Fake(Action change)=>()=>new Transfer(()=>{
        requests++;
        change();
    });
    HttpMessageHandler Never()=>throw new Exception("授权不符时不应开始传输");
    edit.SetPermission(show,"download",false);
    await Denied(()=>db.SavePlayCoreAsync(current,manifest,folder,null,default,Never),"番剧关闭下载后不能仅保存","追踪与下载");
    await Denied(()=>db.ReceivePlayCoreAsync(current,manifest,null,default,Never),"番剧关闭下载后不能出片","追踪与下载");
    edit.SetPermission(show,"download",true);
    var old=current with{Revision="map:expired"};
    await Denied(()=>db.SavePlayCoreAsync(old,manifest,folder,null,default,Never),"仅保存复核同名映射版本","线路已变化");
    await Denied(()=>db.ReceivePlayCoreAsync(old,manifest,null,default,Never),"接收复核同名映射版本","线路已变化");
    await Denied(()=>db.SavePlayCoreAsync(current,manifest,folder,null,default,Fake(()=>{
        edit.SetPermission(show,"download",false);
        edit.SetPermission(show,"download",true);
    })),"保存传输中撤权又恢复仍停止","下载授权");
    await Denied(()=>db.ReceivePlayCoreAsync(current,manifest,null,default,Fake(()=>edit.SetSourceDownload(mx,false))),
        "接收传输中取消来源授权后停止","下载授权");
    edit.SetSourceDownload(mx,true);
    await Denied(()=>db.ReceivePlayCoreAsync(current,manifest,null,default,Fake(()=>{
        var digest=Store.PackDigest(edit.PreviewPack(hit,file,"量子",0));
        edit.ApplyPack(hit,file,"量子",0,digest);
    })),"接收传输中真实更换映射后停止","线路映射");
    await Denied(()=>db.ReceivePlayCoreAsync(current,manifest,null,default,Never),"真实旧映射不再可接收","线路已变化");
    var unmarked=db.SourceRoutes(show,1).Single();
    await Denied(()=>db.SavePlayCoreAsync(unmarked,dummy,folder,null,default,
        ()=>throw new InvalidOperationException("已进入模拟直链传输")),"未标字幕线路仍可单独保存","已进入模拟直链传输");
    await Denied(()=>db.ReceivePlayCoreAsync(unmarked,dummy,null,default,Never),"未标字幕不自动拼接","未确认字幕版本");
    Check(requests==3&&db.SourceRoutes(show,1).Single().Line=="量子"&&
          !Directory.EnumerateFiles(root,"*.mp4",SearchOption.AllDirectories).Any()&&
          !Directory.EnumerateFiles(root,"E*.json",SearchOption.AllDirectories).Any(),
          "隔离库三次只读模拟清单，无分片请求、出片和回执");
}
if(args.Contains("--public")){
    using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=4194304};
    foreach(var (work,sid,title) in works){
        var candidate=Hit(work,title);
        string html=await http.GetStringAsync(candidate.Link);
        var all=new Dictionary<(string,int),string>();
        Policy.Save(rules,[]);
        try{Store.FlowChapters(candidate,html,all);}
        finally{Policy.Save([],rules);}
        var allowed=new Dictionary<(string,int),string>();
        Store.FlowChapters(candidate,html,allowed);
        var banned=all.Where(x=>x.Key.Item1 is "高清" or "非凡").ToArray();
        Check(banned.Any(x=>x.Key.Item1=="高清")&&banned.Where(x=>x.Key.Item1=="高清").All(x=>x.Value.StartsWith($"/play/{work}-{sid}-",StringComparison.Ordinal))&&
            allowed.Count>0&&allowed.Count==all.Count-banned.Length&&allowed.All(x=>x.Key.Item1 is not ("高清" or "非凡")&&all[x.Key]==x.Value)&&
            allowed.Values.All(x=>!Policy.Listed(new Uri(new Uri(candidate.Link),x))),
            $"{title} 详情 {work} 移除高清和非凡共{banned.Length}，保留 "+string.Join("、",allowed.GroupBy(x=>x.Key.Item1).Select(g=>$"{g.Key}{g.First().Value.Split('-')[1]}×{g.Count()}")));
    }
}
string[] preset=["FSDM",Store.FlowId("xfdmnext"),"AniCh"];
db.EnableSource(mx,true);
db.SetSourceDownload(mx,true);
db.PinSource(show,1,mx);
db.EnableSource("AniCh",false);
db.EnableSource(preset[1],false);
db.MoveSource("FSDM",1);
db.UsePrimaryAndAniChDownloads(db.SourceProviders());
Check(!db.SourceDownloadAllowed("AniCh")&&!db.SourceDownloadAllowed(preset[1])&&
    db.SourceProviders().Where(p=>p.Id=="AniCh"||p.Id==preset[1]).All(p=>!p.Enabled),
    "三源预设不重新开启手动关闭的搜索");
db.EnableSource("AniCh",true);
db.EnableSource(preset[1],true);
db.SetSourceDownload(mx,true);
db.MoveSource("FSDM",1);
var previous=db.SourceProviders();
var blockedBefore=Policy.Read();
Check(db.UsePrimaryAndAniChDownloads(previous),"人工重新开启后可切换三源");
var selected=db.SourceProviders();
Check(selected.Take(3).Select(p=>p.Id).SequenceEqual(preset)&&preset.All(db.SourceDownloadAllowed)&&
    selected.Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(preset),"三源顺序和下载授权一致");
var preserved=previous.Where(p=>!preset.Contains(p.Id)).Select((p,i)=>p with{Rank=i+4,DownloadAllowed=false});
Check(selected.Skip(3).SequenceEqual(preserved)&&Policy.Read().SequenceEqual(blockedBefore)&&
    db.PinnedSource(show,1)==mx,"保留其他来源的顺序、搜索开关、规则、黑名单和单季固定来源");
await Reject(()=>db.UsePrimaryAndAniChDownloads(previous),"旧快照不得覆盖已保存的预设","设置已变化");
using(var saved=new Store(RuntimePaths.Database)){
    Check(saved.SourceProviders().SequenceEqual(selected)&&!saved.UsePrimaryAndAniChDownloads(selected),
        "重开保留三源，再次应用无更改");
}
var unmarkedCaption=EditionTags.Classify("","");
Check(preset.Take(2).All(id=>Store.AutomaticEligible(Store.AutomaticEdition(id,unmarkedCaption)))&&
    !Store.AutomaticEligible(Store.AutomaticEdition("AniCh",unmarkedCaption)),"只有番薯、稀饭未标字幕时默认简中");
bool AniChAllowed(string caption)=>Store.AniChSimplified(new(caption,"","线路一",1));
Check(AniChAllowed("简中")&&AniChAllowed("CHS")&&
    new[]{"","繁中","简繁","无字幕","简中 预告片"}.All(label=>!AniChAllowed(label)),
    "AniCh 单简标记不将简繁、繁中或预告误当单简");
var automaticMarks=new[]{"简中","简繁","繁中","无字幕","简中 预告片",""}.Select(label=>EditionTags.Classify("",label)).ToArray();
Check(automaticMarks.Select(Store.AutomaticEligible).SequenceEqual(new[]{true,true,true,false,false,false})&&
    automaticMarks.Select(Store.WatchRank).SequenceEqual(new[]{0,0,1,2,2,2}),
    "自动接收优先简中和简繁，允许繁中候补，拒绝无字幕、预告与未知");
Check(db.AutomaticEligible(show,1,automaticMarks[2]),"默认本季允许已核准的繁中候补");
var crossSite=new Store.WatchCaptionPlan<int>([2,5,3,0,4,1],i=>automaticMarks[i]);
using(var order=crossSite.Choices().GetEnumerator()){
    Check(order.MoveNext()&&order.Current==0&&crossSite.Defer(10,false)&&
        order.MoveNext()&&order.Current==1&&order.MoveNext()&&order.Current==5&&
        order.MoveNext()&&order.Current==10&&order.MoveNext()&&order.Current==2&&!order.MoveNext(),
        "首站标简实繁必须暂存，先验其余简中和可能含简中的未知线，再回读实繁和已标繁中");
}
Check(crossSite.TryProbe("AniCh")&&crossSite.TryProbe("AniCh")&&!crossSite.TryProbe("AniCh")&&
    crossSite.TryProbe(mx),"单站两次未知试探不能耗尽其他站的验片机会");
crossSite.Missing("AniCh");
Check(crossSite.TryProbe("AniCh")&&!crossSite.TryProbe("AniCh"),"HTTP 404 只恢复本站一次未标试探名额");
var sameSite=new Store.WatchCaptionPlan<int>([5],i=>automaticMarks[i]);
using(var order=sameSite.Choices().GetEnumerator()){
    Check(order.MoveNext()&&order.Current==5&&sameSite.Defer(11,true)&&
        order.MoveNext()&&order.Current==11&&!order.MoveNext()&&!sameSite.Defer(12,false),
        "单站多线仍先查简中，最后的繁中不反复延后");
}
db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),"仅简中",false));
Check(!db.AutomaticEligible(show,1,automaticMarks[2])&&db.AutomaticEligible(show,1,automaticMarks[0])&&
    db.AutomaticEligible(show,1,automaticMarks[1])&&!db.AutomaticEligible(show,1,automaticMarks[4]),
    "保存仅简中后自动接收仍拒绝繁中与预告，不排斥可选简中的双语版");
Check(db.UsePrimaryDownloads(selected)&&!db.SourceDownloadAllowed("AniCh")&&
    db.SourceProviders().Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(preset.Take(2)),
    "双源预设仍独立可选");
db.UseAllAdaptedSources();
db.SetSourceDownload(preset[1],false);
db.EnableSource("AniCh",false);
db.MoveSource("AniCh",-1);
var pausedList=db.SourceProviders();
db.UseAllAdaptedSources(false);
using(var restart=new Store(RuntimePaths.Database)){
    restart.UseAllAdaptedSources();
    Check(restart.SourceProviders().SequenceEqual(pausedList),"暂停扩展后重开不重排或恢复手动关闭项");
    restart.UsePrimaryAndAniChDownloads(restart.SourceProviders());
    restart.UsePrimaryDownloads(restart.SourceProviders());
    restart.UseAllAdaptedSources();
    Check(!restart.SourceDownloadAllowed(preset[1])&&!restart.SourceDownloadAllowed("AniCh")&&
        restart.SourceDownloadAllowed(mx)&&Policy.Read().SequenceEqual(blockedBefore),
        "双源、三源和全源切换保留手动关闭及黑名单，其他适配站可继续");
    restart.SetSourceDownload(preset[1],true);
    restart.EnableSource("AniCh",true);
    restart.UsePrimaryAndAniChDownloads(restart.SourceProviders());
    Check(preset.All(restart.SourceDownloadAllowed),"各开关显式恢复后允许再次启用三源");
}
var detected=new ProgrammeAdReport(ProgrammeAdState.Detected,"命中",99,[new(73,"广告","测试")],TimeSpan.Zero);
db.RecordInspection(mx,"测试线路","星港",1,new string('A',64),detected);
db.RecordInspection(mx,"测试线路","星港",2,new string('B',64),detected);
db.RecordInspection(mx,"测试疑似","星港",3,new string('C',64),detected with{State=ProgrammeAdState.Suspected});
using(var seed=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+RuntimePaths.Database)){
    seed.Open();
    using var fill=seed.CreateCommand();
    fill.CommandText="""
        UPDATE playback_inspection SET checked=1;
        WITH RECURSIVE items(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM items WHERE n<2001)
        INSERT INTO playback_inspection
            SELECT 'FSDM','可用线路',printf('%064X',n),'星港',n,'简中','抽检未见广告',99,-1,n+1 FROM items;
        """;
    fill.ExecuteNonQuery();
}
db.RecordInspection("FSDM","可用线路","星港",2002,new string('F',64),
    detected with{State=ProgrammeAdState.NoEvidence,Hits=[]});
using(var reopened=new Store(RuntimePaths.Database)){
    Check(reopened.PlaybackInspectionCount()==2001&&reopened.AllPlaybackInspections().Count==2001&&
        reopened.PlaybackInspections(2000,1) is [{Line:"测试线路",Episode:2,FirstHit:73,Blocked:true}]&&
        !Policy.Listed(mx,"测试疑似"),"跨月抽检保留最近两千条及每条线路最近一次确证，疑似不封禁");
}
var priorRoot=RuntimePaths.TestDirectory;
try{
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"matrix")).FullName;
    using var matrix=new Store(RuntimePaths.Database);
    matrix.UseAllAdaptedSources();
    var providers=matrix.SourceProviders().Where(p=>p.SupportsDownload&&Store.WatchSupported(p.Id)).ToArray();
    Check(providers.Length>3&&preset.All(id=>providers.Any(p=>p.Id==id))&&providers.Any(p=>p.Id==mx),
        "按当前适配器枚举可验片站点，覆盖番薯、稀饭、AniCh、MX 和其他站点");
    const string line="同名测试线";
    foreach(var provider in providers){
        var id=provider.Id;
        Check(!Policy.Listed(id,line),provider.Name+" · 他站同名线路不串封");
        void Record(int ep,ProgrammeAdReport report)=>matrix.RecordInspection(id,line,"隔离验片",ep,ep.ToString("X64"),report);
        Record(1,detected with{State=ProgrammeAdState.Unknown,Hits=[],Samples=0});
        Record(2,detected with{State=ProgrammeAdState.Suspected});
        Record(3,detected with{State=ProgrammeAdState.NoEvidence,Hits=[],Caption="繁中"});
        Record(4,detected with{Hits=[new(0,"疑似推广","仅弱线索")]});
        Record(5,detected with{Hits=[new(400,"画面推广","超出采样范围")]});
        Check(!Policy.Listed(id,line),provider.Name+" · 未完成、疑似、未命中及异常证据均不封线");
        Record(6,detected with{Hits=[new(0,"疑似推广","弱线索"),new(66,"画面推广","命中")]});
        var latest=matrix.PlaybackInspections(0,1).Single();
        Check(latest is {Blocked:true,FirstHit:66,Result:"检测到广告"}&&latest.Source==id&&
            Policy.Listed(id,line)&&!Policy.Listed(id,line+"备用"),provider.Name+" · 仅确证的来源和线路被封，保留确证时间");
    }
    Check(matrix.PlaybackInspectionCount()==providers.Length*6&&
        Policy.Read().Count(rule=>rule.Line==line)==providers.Length,
        $"共 {providers.Length} 个可验片适配器，各 6 种模拟判定，无跨站误封");
}finally{RuntimePaths.TestDirectory=priorRoot;}
Console.WriteLine($"PASS {count} 项，隔离目录 {root}");
sealed class Detail(string url,string body):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        if(request.RequestUri?.AbsoluteUri!=url||request.Method!=HttpMethod.Get)throw new Exception("不应请求其他地址");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,System.Text.Encoding.UTF8,"text/html"),RequestMessage=request});
    }
}
sealed class Transfer(Action change):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        if(request.RequestUri?.AbsoluteUri!="https://media.example.org/episode.m3u8")throw new Exception("不应请求分片");
        change();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("#EXTM3U\n#EXTINF:5,\nsegment.ts\n#EXT-X-ENDLIST\n"),RequestMessage=request});
    }
}
