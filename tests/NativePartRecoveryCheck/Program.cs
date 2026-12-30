using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if((args.Length!=1&&args is not [_,"--series" or "--edit-series" or "--fresh-series" or "--preload-series" or "--series-round" or "--new-split" or "--published-split" or "--series-convert" or "--series-source"])||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("请指定 FFmpeg 和 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-PartFlow-").FullName;
MediaEngine.RejectLinks(root);
Console.WriteLine(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("模拟资料");
// Real NVENC work, with virtual preupload waits on the injected HTTP peers.
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(args is [_,"--series-source"]?8:3));
var ct=timeout.Token;
var ff=Path.GetFullPath(args[0]);
int count=0;
void Check(bool okay,string label){
    if(!okay)throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
async Task Clip(string file,int hz,bool episode=false){
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    await MediaEngine.Run(ff,["-nostdin","-v","error","-xerror","-n","-f","lavfi","-i",
        episode?"color=cyan:size=1920x1080:rate=24":"testsrc2=size=1920x1080:rate=24",
        "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t",episode?"62":"4",
        ..NvencPipeline.Encode(20,RenderSpeed.Fast),"-c:a","aac","-b:a","192k","-ac","2",file],ct);
}
const long uid=927;
const string show="星港",id="90312";
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(ff);
db.UpsertLibraryShow(id,show,show,[],"72");
db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
db.BindBangumi(id,100);
foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(id,permission,true);
var folders=new MediaFolders(Folder("原片"),Folder("成片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
string raw=MediaLibraryPaths.EpisodePath(folders.Download,show,2);
string output=MediaLibraryPaths.EpisodePath(folders.Output,show,2);
string quick=Path.Combine(Folder("拼接素材"),"快速上传.mp4");
string tail=Path.Combine(Folder("拼接素材"),"审核.mp4");
if(args is [_,"--series-source"]){
    await Clip(quick,700);
    await SeriesSourceChecks.Run(db,quick,raw,output,ff,Check,ct);
    return;
}
await Clip(raw,400,args is [_,"--fresh-series" or "--series-round" or "--new-split" or "--published-split" or "--series-convert"]);await Clip(quick,700);await Clip(tail,900);
var config=AutoTailSettings.Read();
await AutoTailSettings.SaveAsync(config,config with{First=[tail]},ct);
if(args is [_,"--series-convert"]){
    await SeriesConversionChecks.Run(db,quick,raw,output,ff,Check,ct);
    return;
}
if(args is [_,"--series-round" or "--new-split" or "--published-split"]){
    await SeriesRoundChecks.Run(db,quick,raw,output,ff,Clip,Check,ct,args[1]=="--new-split",args[1]=="--published-split");
    return;
}
if(args is [_,"--fresh-series"]){
    await FreshSingleChecks.Run(db,folders,quick,raw,output,ff,Clip,Check,ct);
    return;
}
if(args is [_,"--preload-series"]){
    await PreloadSeriesChecks.Run(db,quick,raw,output,ff,Check,ct);
    return;
}
if(args.Length==2){
    await SeriesPartChecks.Run(db,folders,quick,tail,ff,Clip,Check,ct,args[1]=="--edit-series");
    return;
}
var receipt=await LocalEpisodeRender.PrepareAsync(raw,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title=show,output=raw,
    playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
var initial=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
    [new(72,"全12集【星港】【简中字幕】周三更新",0,2,[1,3],true)],1);
var title=NativeLibraryQueue.Build(db,initial,uid,ct).Snapshot.Queue.Items.Single().Title;
var first=new NativePost(uid,72,2,title,receipt.OutputHash,0,"","传输中",DateTimeOffset.UtcNow);
db.ClaimPost(first);
var old=db.AdvancePost(first,"已受理",22,"BV0000000022");
var directory=initial with{Captured=DateTimeOffset.UtcNow,Videos=[..initial.Videos,
    new(old.Aid,old.Bvid,title,-2,"退回仅自见 · 涉嫌色情")]};
db.ObserveReviews(uid,directory);
var held=db.PostingHolds(uid).Single();
Check(held.NeedsNewSource&&held.Episode==2,"合成退回被列为本集停投");
var plan=new EpisodeSplit(1,AutoTailKind.First);
try{await db.ResumePostingHoldAsync(uid,held,directory,ct,plan);throw new Exception("未排除原文件");}
catch(InvalidDataException){Check(db.PostingHolds(uid).Contains(held),"原片未变不允许恢复并拆 P");}
var archive=Path.Combine(root,"old.mp4");
File.Move(raw,archive);
await Clip(raw,440,true);
string hash=MediaEngine.Hash(raw);
try{await db.ResumePostingHoldAsync(uid,held,directory,ct,plan);throw new Exception("只换文件不能恢复");}
catch(InvalidDataException e){Check(e.Message.Contains("核对原片")&&db.PostingHolds(uid).Contains(held),"分 P 选择不替代本集新素材的手动核验");}
await db.CheckPostingHoldAsync(uid,held,directory,ct);
await db.ResumePostingHoldAsync(uid,held,directory,ct,plan);
var active=db.NativeReviews(uid).Single();
Check(active.Split==plan&&active.Aid==old.Aid&&active.Tail=="审核.mp4"&&active.Input?.Digest==hash,
    "恢复记录保留原稿编号、新原片指纹和第一长版拆 P 方案");
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.StartDrill();
var permit=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
bool Current()=>permit.SameScope(db,uid,DateTimeOffset.UtcNow);
Check(db.ReviewCandidates(uid,db.ReviewScope(uid,permit,directory,false)).Contains(active),
    "连续运行自动候选包含本次已恢复单集");
var result=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,active,directory,active.Tail,null,ct,Current)
    ??throw new Exception("恢复分 P 未出片");
var restored=db.NativeReviews(uid).Single();
var parts=Store.ReviewParts(restored)??throw new Exception("缺少分 P 清单");
Check(parts.Length==2&&parts[0].Start==0&&parts[0].Duration==60&&parts[1].Start==60&&
    Math.Abs(parts[1].Duration-2)<.1&&parts[0].File==result.Output&&parts.All(p=>MediaEngine.Hash(p.File)==p.Sha256),
    "自动 NVENC 分 P 后按 60 秒和 2 秒区间保存到同一审核记录");
var managed=db.ManagedRevision(uid,permit,directory)??throw new Exception("受管排片没有读取本次恢复");
Check(managed.Parts!=null&&managed.Parts.SequenceEqual(parts)&&managed.Revision==restored&&
    NativePartUpload.Issue(managed,restored.Digest)==null,"受管排片读到精确有序的两 P 和原稿身份");
using(var opened=await NativePartUpload.OpenAsync(managed,restored.Digest,db,[managed],ct.ThrowIfCancellationRequested,
    new Progress<NativeProgress>(),ct))Check(true,"通过真实投稿前本地文件锁、分辨率和摘要核验，全程不连接上传服务");
NativePost Pending()=>new(uid,72,2,title,restored.Digest,0,"","传输中",DateTimeOffset.UtcNow);
EpisodePart[] Manifest(){
    using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,
        Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString());
    sql.Open();
    using var cmd=sql.CreateCommand();
    cmd.CommandText="SELECT parts FROM native_part_manifest WHERE uid=$0 AND season=72 AND head=2";
    cmd.Parameters.AddWithValue("$0",uid);
    return cmd.ExecuteScalar() is string json?JsonSerializer.Deserialize<EpisodePart[]>(json)!:[];
}
var claim=Pending();
db.ClaimPost(claim,restored,multipart:managed);
Check(db.NativePosts(uid).Single()==claim&&db.PreviousForCleanup(uid).Single()==old&&Manifest().SequenceEqual(parts),
    "同集多 P 只登记一个投稿占位，原回执归档且 P 清单准确");
db.CancelRevisionTransfer(claim,restored);
Check(db.NativePosts(uid).Single()==old&&db.PreviousForCleanup(uid).Length==0&&Manifest().Length==0&&
    db.ManagedRevision(uid,permit,directory)?.Parts?.SequenceEqual(parts)==true,
    "传输取消后回滚原稿和清单，不消耗修订记录，保留成片");
try{db.ClaimPost(Pending(),restored,multipart:managed with{Parts=[parts[0],parts[1] with{Duration=999}]});
    throw new Exception("清单变化仍被接纳");}
catch(InvalidDataException){Check(db.NativePosts(uid).Single()==old&&Manifest().Length==0&&db.PreviousForCleanup(uid).Length==0,
    "篡改分 P 清单会回滚整个领取事务");}
claim=Pending();
db.ClaimPost(claim,restored,multipart:managed);
claim=db.AdvancePost(claim,"提交待核");
try{db.ReleaseQuotaReservation(claim,restored,new TimeoutException(),DateTimeOffset.UtcNow);throw new Exception("未知状态被释放");}
catch(InvalidDataException){Check(db.NativePosts(uid).Single()==claim&&Manifest().SequenceEqual(parts),"未知响应保留占位和全部 P");}
var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.NonPublic|BindingFlags.Static)!
    .CreateDelegate<Func<JsonElement,string,JsonElement>>();
try{parse(JsonSerializer.SerializeToElement(new{code=-400,message="今日投稿次数已达上限"}),"quota-test");throw new Exception();}
catch(InvalidDataException ex)when(NativeCreator.DailyQuotaReached(ex)){
    var now=DateTimeOffset.UtcNow;
    var until=db.ReleaseQuotaReservation(claim,restored,ex,now);
    Check(until==now.AddHours(24)&&db.NativePosts(uid).Single()==old&&Manifest().Length==0&&
        db.PreviousForCleanup(uid).Length==0&&db.NativeReviews(uid).Single()==restored,
        "模拟明确额度拒绝后恢复原稿和 24 小时冷却，不丢审核记录");
}
Check(MediaEngine.Hash(archive)==receipt.SourceHash&&MediaEngine.Hash(output)==receipt.OutputHash&&
    MediaEngine.Hash(raw)==hash&&parts.All(x=>MediaEngine.Hash(x.File)==x.Sha256),"初片、原片和拆分后的两 P 均未被覆盖");
foreach(string path in new[]{archive,output,raw,quick,tail}.Concat(parts.Select(x=>x.File))){
    if(!Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("隔离目录不匹配");
    MediaEngine.RejectLinks(path);
    File.Delete(path);
}
