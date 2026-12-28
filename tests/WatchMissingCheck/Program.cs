using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args is not ([_] or [_,"--handoff"]))throw new ArgumentException("请传入测试用 ffmpeg.exe 路径，可加 --handoff 验证 GPU 接力。");
bool handoff=args.Length==2;
var tool=Path.GetFullPath(args[0]);
var root=Directory.CreateTempSubdirectory("Xuji-WatchMissing-").FullName;
RuntimePaths.TestDirectory=root;
var app=Directory.CreateDirectory(Path.Combine(root,"app")).FullName;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app+Path.DirectorySeparatorChar);
if(TrackedLocalFiles.Locate()!=null)throw new Exception("not isolated");
using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=cts.Token;
static void Require(bool ok,string reason){
    if(!ok)throw new Exception(reason);
}
async Task<byte[]> Sample(string size){
    var file=Path.Combine(root,size+".mp4");
    await MediaEngine.Run(tool,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=teal:s="+size+":r=2",
        "-f","lavfi","-i","anullsrc=cl=mono:r=16000","-t","100","-threads","1","-c:v","libx264",
        "-preset","ultrafast","-pix_fmt","yuv420p","-c:a","aac","-movflags","+faststart",file],ct);
    return File.ReadAllBytes(file);
}
var good=handoff?await GpuHandoff.Sample(root,tool,ct):await Sample("1920x1080");
var low=handoff?Array.Empty<byte>():await Sample("1280x720");
var path=RuntimePaths.Database;
using var db=new Store(path);
var folders=MediaLibraryPaths.ReadForEdit();
MediaLibraryPaths.Save(db,folders,folders);
var entry=new BangumiEntry(123456,"星港假期","星港假期",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
if(handoff)db.UpsertLibraryShow(show,entry.Name,entry.Name,[],"72");
db.ConfigureEncoder(tool);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.SetPermission(show,"download",true);
Require(!db.Shows().Single().Upload,"posting must stay disabled");
db.SetSourceDownload("FSDM",true);
const string search="""[{"title":"星港假期","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""";
const string detail="""<html><body><h1>星港假期</h1><a href="/vodplay/Guard36-1-9.html">第2话</a></body></html>""";
Require(db.ImportSourcePage("FSDM",show,1,search)==1,"search");
db.BindSource(db.SourceCandidates(show,1).Single(),true);
db.StartDrill();
await db.RefreshOnlineEpisodesCoreAsync(db.SourceCandidates(show,1).Single(),true,new Handler(_=>
    new(HttpStatusCode.OK){Content=new StringContent(detail,Encoding.UTF8,"text/html")}),ct,db.Control().Generation);
var route=db.SourceOptions(show,1).Single();
db.SaveProof(db.Shows().Single(),1,entry.Id,[new(2,2,"2025-01-01")],
    [new SourceCheck(route.Provider,"匹配","完成",1){Numbers=[2],Selected=[2],ExactTitle=route.Title,Line=route.Line}]);
var dest=MediaLibraryPaths.EpisodePath(folders.Download,entry.Name,2);
var output=MediaLibraryPaths.EpisodePath(folders.Output,entry.Name,2);
int resolved=0,received=0;
Action? during=null;
byte[] media=good;
Task<PlayMedia> Resolve(PlayPageRequest req,CancellationToken token){
    token.ThrowIfCancellationRequested();
    Require(req.Show==show&&req.Season==1&&req.Episode==2&&req.Source=="FSDM","identity");
    resolved++;
    return Task.FromResult(new PlayMedia(new Uri("https://media.example.org/trial.mp4"),"GET",Page:req.Page));
}
HttpMessageHandler Transport()=>new Handler(req=>{
    Require(req.RequestUri!.Host=="media.example.org"&&req.Method==HttpMethod.Get&&!req.Headers.Contains("Cookie"),"request");
    received++;
    during?.Invoke();
    var film=new ByteArrayContent(media);
    film.Headers.ContentType=new("video/mp4");
    return new(HttpStatusCode.OK){Content=film};
});
Task<string> Tick(Store store,string tail="")=>store.WatchDownloadCore(tail,Resolve,ct,Transport,(_,_)=>Task.FromResult(detail));
string? Sql(string query,string? receipt=null){
    using var connection=new SqliteConnection($"Data Source={path};Pooling=False");
    connection.Open();
    using var cmd=connection.CreateCommand();
    cmd.CommandText=query;
    if(receipt!=null)cmd.Parameters.AddWithValue("$receipt",receipt);
    return cmd.ExecuteScalar()?.ToString();
}
string Receipt()=>Sql("SELECT receipt FROM watch_play")??throw new Exception("missing receipt");
var first=await Tick(db);
Require(received==1&&File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(good),"initial receive "+first);
string initial=Receipt();
if(handoff){
    await GpuHandoff.Verify(root,tool,db,show,dest,output,tail=>Tick(db,tail),Sql,ct);
    Require(received==1&&resolved==1,"local handoff must not download");
    db.Stop();
    return;
}
File.Move(dest,Path.Combine(root,"first.mp4"));
// A prior traditional release is a valid fallback in the default mode.
// Recovery must still resolve and verify the current media independently.
var fallback=JsonNode.Parse(initial)!;
fallback["Line"]="繁中";
fallback["InspectedCaption"]="繁中";
var previous=fallback.ToJsonString();
Sql("UPDATE watch_play SET receipt=$receipt",previous);
using(var again=new Store(path)){
    var report=await Tick(again);
    Require(received==2&&File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(good),"recover "+report);
    Require(Receipt()!=previous&&Sql("SELECT count(*) FROM watch_play")=="1","replace receipt in place");
    await Tick(again);
    Require(received==2&&resolved==2&&db.Intakes().Count==0&&db.RenderJobs().Count==0,"receive once");
}
Console.WriteLine("PASS default fallback permits recovery of a missing traditional release once after reopening");
File.Move(dest,Path.Combine(root,"second.mp4"));
var savedReceipt=Receipt();
async Task<string> Held(string label){
    var before=Sql("SELECT receipt FROM watch_play");
    var requests=(resolved,received);
    var report=await Tick(db);
    Require((resolved,received)==requests&&Sql("SELECT receipt FROM watch_play")==before&&
        Sql("SELECT count(*) FROM watch_retry")=="0",label+" unexpectedly scheduled: "+report);
    Console.WriteLine("PASS "+label);
    return report;
}
async Task Existing(string label,string file){
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllBytes(file,[45,46,47]);
    await Held(label);
    Require(File.ReadAllBytes(file).SequenceEqual(new byte[]{45,46,47}),label+" changed");
    File.Move(file,Path.Combine(root,label+".fixture"));
}
await Existing("alternate MKV",Path.ChangeExtension(dest,".mkv"));
await Existing("flat padded peer",Path.Combine(folders.Download,$"《{entry.Name}》第002集.mp4"));
await Existing("original sidecar",dest+".download.json");
await Existing("output exists",output);
await Existing("render receipt",Path.Combine(folders.Output,".序集工作区","本地排片",entry.Name,"E002.json"));
db.SetPermission(show,"upload",true);
await Existing("manual file during handoff",dest);
db.SetPermission(show,"upload",false);
void Change(string? json)=>Sql("UPDATE watch_play SET receipt=$receipt",json);
async Task Damaged(string label,Action<JsonNode> edit){
    var node=JsonNode.Parse(savedReceipt)!;
    edit(node);
    Change(node.ToJsonString());
    await Held(label);
    Change(savedReceipt);
}
await Damaged("wrong subject",n=>n["Subject"]=123455);
await Damaged("wrong show",n=>n["Gap"]!["Id"]="BGM123455");
await Damaged("wrong season",n=>n["Route"]!["Season"]=2);
await Damaged("wrong episode",n=>n["Gap"]!["Episode"]=1);
await Damaged("wrong source",n=>n["Gap"]!["Site"]="other");
await Damaged("wrong mapping",n=>n["Route"]!["Original"]=3);
await Damaged("changed directory",n=>n["Source"]=Path.Combine(root,"other","other.mp4"));
await Damaged("relative path",n=>n["Source"]="elsewhere.mp4");
await Damaged("missing route",n=>n["Route"]=null);
await Damaged("invalid digest",n=>n["Digest"]=new string('x',64));
await Damaged("repair source",n=>n["RepairOf"]="BVtrial");
await Damaged("non-programme captions",n=>n["Line"]="简中 预告片");
Sql("UPDATE watch_play SET intake=77");
await Held("already linked");
Sql("UPDATE watch_play SET intake=NULL");
Sql("""
    INSERT INTO local_intake(site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen)
    SELECT 'FSDM',show,season,episode,'src','tail','local','output','encoder','digest','tail_hash',1,0,'paused',0 FROM watch_play
    """);
await Held("paused intake");
Sql("UPDATE local_intake SET episode=1,source=$receipt",dest);
await Held("another intake used this exact path");
Sql("DELETE FROM local_intake");
Sql("""
    INSERT INTO render_jobs(show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
    SELECT show,$receipt,'tail','output','ffmpeg','ffprobe','digest','tail_hash','queued',1 FROM watch_play
    """,dest);
await Held("render job");
Sql("DELETE FROM render_jobs");
var session=new object();
db.IndexPublished(session,17,new(DateTimeOffset.UtcNow,[new(9,"BVpublic","《星港假期》第2集",0,"")],[],1));
await Held("public video outside collection");
Store.ClearPublished(session);
db.ClaimPost(new(17,1001,2,"《星港假期》第2集","fixture",0,"","pending",DateTimeOffset.UtcNow));
await Held("pending native post");
Sql("DELETE FROM native_posts");
Sql("INSERT INTO online_watch_hold(host,since) VALUES('www.fsdm03.com',0)");
await Held("site pause");
Require(db.OnlineWatchHolds().Single()=="www.fsdm03.com","hold changed");
Sql("DELETE FROM online_watch_hold");
Sql("""
    CREATE TABLE IF NOT EXISTS episode_subscription(show TEXT NOT NULL,season INTEGER NOT NULL,mode TEXT NOT NULL,
        expression TEXT NOT NULL,PRIMARY KEY(show,season));
    INSERT INTO episode_subscription SELECT show,season,'跳过','2' FROM watch_play
    """);
await Held("manual exclusion");
Sql("DELETE FROM episode_subscription");
var rules=PlaybackLineBlocklist.Read();
db.Stop();
PlaybackLineBlocklist.Save(rules,[..rules,new("FSDM",route.Line,"trial")]);
db.StartDrill();
await Held("blocked line");
db.Stop();
PlaybackLineBlocklist.Save(PlaybackLineBlocklist.Read(),rules);
db.StartDrill();
File.WriteAllBytes(dest,low);
await LocalProgrammeQuality.ProbeAsync(dest,tool,ct,true);
Require(LocalProgrammeQuality.KnownLow(dest),"720p not recognized");
var warning=await Held("low manual replacement");
Require(warning.Contains("1080p")&&warning.Contains("已保留"),warning);
Sql("DELETE FROM watch_play");
warning=await Held("low without receipt");
Require(warning.Contains("1080p")&&warning.Contains("已保留"),warning);
await Held("no busy retry on manual low");
Require(File.ReadAllBytes(dest).SequenceEqual(low),"manual 720p changed");
var flat=Path.Combine(folders.Download,Path.GetFileName(dest));
File.Move(dest,flat);
await LocalProgrammeQuality.ProbeAsync(flat,tool,ct,true);
warning=await Held("flat manual low");
Require(warning.Contains("1080p")&&warning.Contains("已保留"),warning);
File.Move(flat,Path.Combine(root,"manual.mp4"));
Sql("INSERT INTO watch_play(show,season,episode,receipt) VALUES('BGM123456',1,2,$receipt)",savedReceipt);
media=low;
var failed=await Tick(db);
Require(received==3&&!File.Exists(dest)&&Receipt()==savedReceipt,"720p transfer must not be committed "+failed);
await Tick(db);
Require(received==3,"failed transfer retried immediately");
Console.WriteLine("PASS 720p recovery rejected and retry delayed");
Sql("DELETE FROM watch_retry");
// Change the fixture to a receipt created under the current policy. A stale
// Edition revision would independently reject it before the caption check.
db.Stop();
db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),"仅简中",false));
var strict=db.SourceOptions(show,1).Single();
Require(strict.Edition is {Mode:"仅简中"}&&strict==(route with{Edition=strict.Edition}),"strict policy lost the current mapping");
var current=JsonNode.Parse(savedReceipt)!;
current["Route"]=System.Text.Json.JsonSerializer.SerializeToNode(strict);
savedReceipt=current.ToJsonString();
Change(savedReceipt);
db.StartDrill();
await Damaged("traditional captions blocked in simplified-only mode",n=>{
    n["Line"]="繁中";
    n["InspectedCaption"]="繁中";
});
// The original simplified route must still reach the transfer below.
media=good;
during=()=>File.WriteAllBytes(dest,low);
var conflict=await Tick(db);
Require(received==4&&File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(low)&&Receipt()==savedReceipt,
    "file appeared during recovery "+conflict);
Console.WriteLine("PASS concurrent file and prior receipt retained");
db.Stop();

sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var response=respond(request);
        response.RequestMessage=request;
        return Task.FromResult(response);
    }
}
