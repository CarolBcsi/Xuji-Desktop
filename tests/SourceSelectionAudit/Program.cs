using Microsoft.Data.Sqlite;
using Xuji.Core;

bool expansion=args.SequenceEqual(["--expansion-once"]);
bool live=expansion||args.SequenceEqual(["--public-once"]);
if(!live&&args.Length!=0)throw new ArgumentException();
static void Require(bool ok,string text){
    if(!ok)throw new Exception(text);
}
var root=Directory.CreateTempSubdirectory("xuji-catalog-only-").FullName;
RuntimePaths.TestDirectory=root;
try{
    SourceNetwork.Mode="系统代理"; // Disable automatic second route on connection failures.
    using var db=new Store(RuntimePaths.Database);
    var bundled=AnimeFlowUpstreamTracker.BundledSources();
    db.RefreshAnimeFlowDirectory(bundled);
    var original=db.SourceProviders();
    var allowed=original.Where(x=>x.DownloadAllowed).Select(x=>x.Name).ToArray();
    Require(bundled.Length==20&&original.Count(x=>x.Family!="Animeko")==23&&
        original.Single(x=>x.Family=="Animeko") is {Id:"Mikan",Enabled:true,DownloadAllowed:false,SupportsDownload:false}&&
        allowed.SequenceEqual(["原站 FSDM","xfdmnext"])&&
        original.Where(x=>db.SourceDownloadAllowed(x.Id)).Select(x=>x.Name).SequenceEqual(allowed),"default grants");
    Console.WriteLine($"{DateTimeOffset.Now:O} | 临时空库 | 内置目录 {bundled.Length} | 来源 {original.Length} | 允许下载 {string.Join(" 和 ",allowed)}");
    var ads=PlaybackLineBlocklist.Read();
    Require(ads.Length==7&&ads.Count(x=>x.Source==Store.FlowId("MX动漫"))==2&&
        PlaybackLineBlocklist.Listed(Store.FlowId("大米星球"),"极速蓝光- S")&&!PlaybackLineBlocklist.Listed(Store.FlowId("大米星球"),"极速蓝光-R"),"blocklist count");
    foreach(var p in original){
        var lines=string.Join("、",ads.Where(a=>a.Source==p.Id).Select(x=>x.Line));
        Console.WriteLine($"DEFAULT | {p.Name} | 搜索 {p.Enabled} | 下载 {p.DownloadAllowed} | 排除 {lines}");
    }
    const string title="冷淡的佐藤同学只对我撒娇";
    // One public spelling. Never submit the Japanese alias after a valid miss.
    var item=new BangumiEntry(634708,title,title,2,2026);
    db.SaveBangumiCalendar([item]);
    var show=db.TrackBangumi(item);
    Require(Store.SearchSpellings(db.Shows().Single(),item,1).SequenceEqual([title]),"alias");
    // milimili uses the same exact catalogue request as 次元城. The distinct player
    // plug-in is covered in the offline route test, not a second live search.
    string[] selected=expansion?["量子资源网",AnimeFlowProfiles.NeoSekai,"次元城","大米星球"]:["动漫KIKU","动漫巴士","嘀嗒影视"];
    foreach(var p in original.Where(x=>x.Enabled&&!selected.Contains(x.Name)))db.EnableSource(p.Id,false);
    foreach(var name in selected)db.EnableSource(original.Single(p=>p.Name==name).Id,true);
    void Guard(){
        var rows=db.SourceProviders();
        Require(rows.Where(x=>x.Enabled).Select(x=>x.Name).Order().SequenceEqual(selected.Order()),"search scope");
        Require(rows.Select(x=>x.DownloadAllowed).SequenceEqual(original.Select(x=>x.DownloadAllowed))&&!rows.Any(x=>db.SourceDownloadAllowed(x.Id)),"grant changed");
        Require(db.Control().Intent=="stopped"&&db.SourceCandidates(show,1).Length==0,"unexpected write");
    }
    Guard();
    foreach(var p in db.SourceProviders().Where(x=>x.Enabled)){
        var url=Store.LookupAddress(p,title)!;
        Require(url.Scheme=="https"&&(p.Name=="次元城"?url.Host=="bgmapi.anibt.net"&&p.Profile!.Method=="POST":
            p.Profile!.Method=="GET"&&p.Profile.BaseUrl.StartsWith("https://"+url.Host)),"origin mismatch");
        Console.WriteLine($"PLAN | {p.Name} | {url.Host} | {p.Profile!.Method}");
    }
    if(!live)return;
    Console.WriteLine($"LIVE | {title} | Bangumi 634708 S1E1 | 仅中文搜索及精确匹配后的详情 | 无账号、无播放、无媒体请求");
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(85));
    var result=await db.InspectSourcesAsync(show,1,new Steps(),timeout.Token,includeSignedIn:false);
    Require(result.Length==original.Length&&result.Where(x=>!selected.Contains(x.Provider)).All(x=>x.Search=="已停用"),"unexpected provider");
    foreach(var row in result.Where(x=>selected.Contains(x.Provider)))
        Console.WriteLine($"RESULT | {row.Provider} | {row.Search} | {row.Detail} | E1={row.Numbers.Contains(1)} | 简中E1={row.Simplified.Contains(1)}");
    Guard();
    Console.WriteLine($"{DateTimeOffset.Now:O} | PASS 范围及授权未变，未落库候选，无正式任务");
}finally{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root,true);
}
sealed class Steps:IProgress<string>{
    public void Report(string message)=>Console.WriteLine($"{DateTimeOffset.Now:O} | {message}");
}
