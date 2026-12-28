using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args.Length!=1)throw new ArgumentException("请传入隔离测试用 ffmpeg.exe 的路径，同目录需有 ffprobe.exe。");
var encoder=Path.GetFullPath(args[0]);
string root=Directory.CreateTempSubdirectory("Xuji-SubtitleUpgrade-").FullName;
RuntimePaths.TestDirectory=root;
var app=Directory.CreateDirectory(Path.Combine(root,"app")).FullName;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app+Path.DirectorySeparatorChar);
if(TrackedLocalFiles.Locate()!=null)throw new InvalidOperationException("测试目录隔离失败。");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timeout.Token;
int passed=0;
void Check(bool ok,string why){
    if(!ok)throw new InvalidOperationException(why);
    Console.WriteLine($"PASS {++passed} {why}");
}
async Task<(byte[] Data,string Digest,MediaInfo Info)> Movie(string color){
    var path=Path.Combine(root,color+".mp4");
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c="+color+":s=1920x1080:r=2",
        "-f","lavfi","-i","anullsrc=cl=mono:r=16000","-t","100","-threads","1","-c:v","libx264",
        "-preset","ultrafast","-pix_fmt","yuv420p","-c:a","aac","-movflags","+faststart",path],ct);
    var media=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")).Probe(path,ct);
    return (File.ReadAllBytes(path),MediaEngine.Hash(path),media);
}
var prior=await Movie("teal");
var fresh=await Movie("blue");
var storePath=RuntimePaths.Database;
using var db=new Store(storePath);
var folders=MediaLibraryPaths.ReadForEdit();
Check(folders.Download.StartsWith(root)&&folders.Output.StartsWith(root),"媒体根目录与真实素材隔离");
MediaLibraryPaths.Save(db,folders,folders);
var entry=new BangumiEntry(123456,"星港假期","星港假期",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
db.ConfigureEncoder(encoder);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.SetPermission(show,"download",true);
db.SetSourceDownload("FSDM",true);
const string search="""[{"title":"星港假期","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""";
const string detail="""<html><body><h1>星港假期</h1><a href="/vodplay/Guard36-1-9.html">第2话</a></body></html>""";
Check(db.ImportSourcePage("FSDM",show,1,search)==1,"仅导入测试番剧");
db.BindSource(db.SourceCandidates(show,1).Single(),true);
db.StartDrill();
await db.RefreshOnlineEpisodesCoreAsync(db.SourceCandidates(show,1).Single(),true,new Handler(_=>
    new(HttpStatusCode.OK){Content=new StringContent(detail,Encoding.UTF8,"text/html")}),ct,db.Control().Generation);
var route=db.SourceOptions(show,1).Single();
db.SaveProof(db.Shows().Single(),1,entry.Id,[new(2,2,"2025-01-01")],
    [new SourceCheck(route.Provider,"匹配","完成",1){Numbers=[2],Selected=[2],ExactTitle=route.Title,Line=route.Line}]);
var dest=MediaLibraryPaths.EpisodePath(folders.Download,entry.Name,2);
var output=MediaLibraryPaths.EpisodePath(folders.Output,entry.Name,2);
var oldCache=ProgrammeAdCache.For(prior.Digest,prior.Data.Length,prior.Info);
var newCache=ProgrammeAdCache.For(fresh.Digest,fresh.Data.Length,fresh.Info);
ProgrammeAdReport Scan(string caption)=>new(ProgrammeAdState.NoEvidence,"隔离样本",
    (int)Math.Ceiling(prior.Info.Duration/ProgrammeAd.Step),[],TimeSpan.Zero){Caption=caption};
var clock=DateTimeOffset.UtcNow;
var testMedia=new PlayMedia(new Uri("https://media.example.org/isolated.mp4?token=old"),"GET");
var refreshed=new PlayMedia(new Uri("https://media.example.org/isolated.mp4?token=new"),"GET");
InvalidDataException Reject(ProgrammeAdReport report){
    var ex=new InvalidDataException("非中文");ex.Data["AdReport"]=report;return ex;
}
foreach(var invalid in new[]{Scan("未知"),Scan("繁中"),Scan("非中文") with{Samples=0},
    Scan("非中文") with{State=ProgrammeAdState.Unknown},Scan("非中文") with{State=ProgrammeAdState.Suspected}})
    db.RememberNonChineseMedia(route,"测试",testMedia,Reject(invalid),clock);
Check(!db.WatchMediaCooling(route,"测试",testMedia,clock),"无实证、未完成、疑似广告不会加入外文退避");
db.RememberNonChineseMedia(route,"测试",testMedia,Reject(Scan("非中文")),clock);
using(var again=new Store(storePath)){
    var reason=again.WatchMediaCoolingReason(route,"测试",refreshed,clock);
    Check(reason!=null&&reason.Contains("非中文")&&!reason.Contains("404"),"外文退避重开可读且不会标为 404");
    Check(!again.WatchMediaCooling(route with{Episode=3},"测试",testMedia,clock)&&
        !again.WatchMediaCooling(route,"另一条",testMedia,clock)&&
        !again.WatchMediaCooling(route,"测试",new(new Uri("https://media.example.org/other.mp4"),"GET"),clock)&&
        !again.WatchMediaCooling(route,"测试",testMedia,clock.AddHours(1).AddSeconds(1))&&
        !PlaybackLineBlocklist.Listed(route.Source,"测试"),"只退避同集同线同媒体，其他集和地址不受影响，到期可重试");
    again.RememberMissingMedia(route,"测试",testMedia,clock.AddMinutes(30));
    Check(again.WatchMediaCoolingReason(route,"测试",testMedia,clock.AddMinutes(61))?.Contains("404")==true&&
        !again.WatchMediaCooling(route,"测试",testMedia,clock.AddMinutes(91)),"404 与字幕退避分别计时");
}

int requests=0;
byte[] bytes=prior.Data;
string mediaId="initial";
Task<PlayMedia> Resolve(PlayPageRequest req,CancellationToken token){
    token.ThrowIfCancellationRequested();
    if(req.Show!=show||req.Season!=1||req.Episode!=2||req.Source!="FSDM")throw new InvalidOperationException("测试线路变化");
    return Task.FromResult(new PlayMedia(new Uri("https://media.example.org/"+mediaId+".mp4"),"GET",Page:req.Page));
}
HttpMessageHandler Transport()=>new Handler(req=>{
    if(req.RequestUri!.Host!="media.example.org"||req.Headers.Contains("Cookie"))throw new InvalidOperationException("拒绝非测试媒体");
    requests++;
    var content=new ByteArrayContent(bytes);
    content.Headers.ContentType=new("video/mp4");
    return new(HttpStatusCode.OK){Content=content};
});
Task<string> Tick()=>db.WatchDownloadCore("",Resolve,ct,Transport,(_,_)=>Task.FromResult(detail));
string? Sql(string query){
    using var cx=new SqliteConnection($"Data Source={storePath};Pooling=False");
    cx.Open();using var cmd=cx.CreateCommand();cmd.CommandText=query;
    return cmd.ExecuteScalar()?.ToString();
}
string Receipt()=>Sql("SELECT receipt FROM watch_play")??throw new Exception("无接收凭据");
using(ProgrammeAdGuard.WithScanner((file,enc,info,token,digest,progress)=>Task.FromResult(Scan("简中")))){
    var first=await Tick();
    Check(File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(prior.Data)&&!db.Shows().Single().Upload,
        "初次隔离收件，不发布 "+first);
}
var before=Receipt();
Check(ProgrammeAdGuard.ScreenCaption(prior.Digest)==null,"隔离扫描不污染共享字幕证据");
bytes=fresh.Data;
mediaId="candidate";
// Simulate a different process observing the original after registration.
oldCache.Put(Scan("非中文"));
newCache.Put(Scan("简中"));
async Task Protected(string label){
    int count=requests;
    var result=await Tick();
    Check(requests==count&&Receipt()==before&&File.ReadAllBytes(dest).SequenceEqual(prior.Data),label+" "+result);
}
Sql("UPDATE watch_play SET intake=97");
await Protected("已接收的原片不替换");
Sql("UPDATE watch_play SET intake=NULL");
File.WriteAllText(dest+".download.json","{}");
await Protected("手动下载旁证阻止替换");
File.Move(dest+".download.json",Path.Combine(root,"manual.json"));
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllBytes(output,[1,2,3]);
await Protected("已有出片保留原件");
File.Move(output,Path.Combine(root,"rendered.mp4"));
var renderLock=Path.Combine(folders.Output,".序集工作区","本地排片",entry.Name,"E002.json.lock");
Directory.CreateDirectory(Path.GetDirectoryName(renderLock)!);
File.WriteAllBytes(renderLock,[0]);
await Protected("正在出片的原片保持不动");
File.Move(renderLock,Path.Combine(root,"past.lock"));
using(var reading=new FileStream(dest,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
    await Protected("即便播放器允许重命名也不替换在用原片");
using(ProgrammeAdGuard.WithScanner((file,enc,info,token,digest,progress)=>Task.FromResult(Scan("未知")))){
    int count=requests;
    var result=await Tick();
    Check(requests>count&&Receipt()==before&&File.ReadAllBytes(dest).SequenceEqual(prior.Data),
        "未知字幕不能替换已核实的外文原片 "+result);
}
mediaId="replacement";
// NextWatchGroup grants a ten-minute retry lease before each attempt.
// Assert the live lease and then advance this test episode's clock only.
await Protected("候选字幕未核实后遵守本集重试时间");
Check(long.Parse(Sql("SELECT due FROM watch_retry WHERE season=1 AND episode=2")!)>DateTimeOffset.UtcNow.UtcTicks,
    "失败后保留未来重试时刻");
Sql("UPDATE watch_retry SET due=1 WHERE season=1 AND episode=2");
var replaced=await Tick();
Check(File.ReadAllBytes(dest).SequenceEqual(fresh.Data)&&Receipt()!=before&&
    JsonNode.Parse(Receipt())!["InspectedCaption"]!.GetValue<string>()=="简中"&&
    Sql("SELECT count(*) FROM watch_play")=="1","桌面同指纹实测外文触发安全换源 "+replaced);
int final=requests;
await Tick();
Check(requests==final&&db.Intakes().Count==0&&db.RenderJobs().Count==0,"合格片不反复替换，不自动出片或投稿");
db.Stop();
Console.WriteLine($"PASS {passed} isolated checks");

sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var response=respond(request);
        response.RequestMessage=request;
        return Task.FromResult(response);
    }
}
