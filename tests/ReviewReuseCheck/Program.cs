using System.Text.Json;
using Xuji.Core;

if(args.Length!=2||!Path.GetFullPath(args[1]).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("请指定 FFmpeg 和 E 盘隔离测试目录。");
var encoder=Path.GetFullPath(args[0]);
var root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(args[1]),"reuse-"+Guid.NewGuid().ToString("N"))).FullName;
MediaEngine.RejectLinks(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("隔离资料");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
var ct=timeout.Token;
int checks=0;
void Check(bool success,string message){
    if(!success)throw new Exception(message);
    Console.WriteLine($"PASS {++checks} {message}");
}
async Task Clip(string path,int seconds,int hz,bool full=false){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-xerror","-n","-f","lavfi","-i",
        full?"testsrc2=size=1920x1080:rate=24":"color=red:size=640x360:rate=24",
        "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t",seconds.ToString(),
        ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
}
const long uid=927;
const string show="星港",id="90312";
var dirs=new MediaFolders(Folder("原片"),Folder("成片"));
var source=MediaLibraryPaths.EpisodePath(dirs.Download,show,2);
var output=MediaLibraryPaths.EpisodePath(dirs.Output,show,2);
var quick=Path.Combine(root,"快速上传.mp4");
var first=Path.Combine(root,"审核.mp4");
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(encoder);
db.UpsertLibraryShow(id,show,show,[],"72");
db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
db.BindBangumi(id,100);
foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(id,permission,true);
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),dirs);
await Clip(source,4,450,true);
await Clip(quick,1,640);
await Clip(first,2,720);
File.WriteAllText(source+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title=show,output=source,
    playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
var receipt=await LocalEpisodeRender.PrepareAsync(source,output,encoder,quick,null,ct,ct.ThrowIfCancellationRequested);
var start=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
    [new(72,"星港",0,2,[1,3],true)],1);
var item=NativeLibraryQueue.Build(db,start,uid,ct).Snapshot.Queue.Items.Single();
var claim=new NativePost(uid,72,2,item.Title,receipt.OutputHash,0,"","传输中",DateTimeOffset.UtcNow);
db.ClaimPost(claim);
var post=db.AdvancePost(claim,"已受理",22,"BV0000000022");
CreatorDirectory directory=start;
NativeReview Observe(int state,string reason){
    directory=start with{Captured=DateTimeOffset.UtcNow,
        Videos=[..start.Videos,new(post.Aid,post.Bvid,post.Title,state,reason)]};
    db.ObserveReviews(uid,directory);
    return db.NativeReviews(uid).Single();
}
NativeReview Cycle(){
    Observe(-30,"审核中");
    return Observe(-2,"退回仅自见 · 请修改");
}
Task<CutResult?> Render(NativeReview current,string tail,Func<bool>? active=null)=>
    NativeReviewMedia.RenderAsync(RuntimePaths.Database,current,directory,tail,null,ct,active??(()=>true));
var archive=NativeReviewMedia.ManagedFolder(uid,show);
int Count()=>Directory.GetFiles(archive,"*.mp4").Length;
var rejected=Observe(-2,"退回仅自见 · 请修改");
var draft=await Render(rejected,first)??throw new Exception("初次修订失败");
Check(Path.GetDirectoryName(draft.Output)==Path.Combine(dirs.Output,show,"投稿修订",uid.ToString())&&
    db.RevisionFolders(uid).Contains(archive)&&db.IsManagedRevisionFile(ReviewNow(),draft.Output)&&
    !db.IsManagedRevisionFile(ReviewNow() with{Uid=uid+1},draft.Output)&&
    !db.IsManagedRevisionFile(ReviewNow(),output)&&!Directory.GetFiles(NativeReviewMedia.OutputFolder(uid),"*.mp4").Any()&&
    MediaEngine.Hash(output)==receipt.OutputHash,"修订与普通成片隔离，工作区不残留待投稿成片");
NativeReview ReviewNow()=>db.NativeReviews(uid).Single();
int Recover(bool enabled=true)=>db.RequeueMissingRevisions(uid,new HashSet<(long,int)>{(72,2)},directory,_=>enabled,ct);
var beforeMissing=ReviewNow();
using(var lease=NativeTransferLease.Begin(RuntimePaths.Database,uid)){
    File.Move(draft.Output,Path.Combine(root,"模拟已移走的初次修订.mp4"));
    Check(Recover()==0&&ReviewNow()==beforeMissing,"传输锁未释放不能重新排片");
}
Check(Recover(false)==0&&ReviewNow()==beforeMissing,"缺件期间已撤销授权不能重排");
using(var busy=NativeReviewMedia.ClaimRevision(beforeMissing,NativeReviewMedia.OutputFolder(uid)))
    Check(Recover()==0&&ReviewNow()==beforeMissing,"原稿正在处理不能重排缺件");
using(var busy=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.None))
    Check(Recover()==0&&ReviewNow()==beforeMissing,"原片占用时不解除修订绑定");
var parking=Path.Combine(root,"模拟离线目录");
Directory.Move(archive,parking);
Check(Recover()==0&&ReviewNow()==beforeMissing,"目录不可用不按单文件缺失处理");
Directory.Move(parking,archive);
void Fixture(string sql){
    using var connection=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+RuntimePaths.Database);
    connection.Open();
    using var command=connection.CreateCommand();
    command.CommandText=sql;
    command.ExecuteNonQuery();
}
Fixture("""
    CREATE TABLE IF NOT EXISTS native_part_checkpoint(uid INTEGER,season INTEGER,ep INTEGER,origin TEXT,slot TEXT,
        expires INTEGER,data BLOB,PRIMARY KEY(uid,season,ep));
    INSERT INTO native_part_checkpoint VALUES(927,72,2,'test','held',9223372036854775807,NULL);
    """);
Check(Recover()==0&&ReviewNow()==beforeMissing,"未释放的断点禁止重排");
Fixture("DELETE FROM native_part_checkpoint WHERE uid=927 AND season=72 AND ep=2");
Fixture("""
    CREATE TABLE IF NOT EXISTS native_edit_attempts(
        uid INTEGER NOT NULL,aid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
        before_cid INTEGER,target_cid INTEGER NOT NULL,sent TEXT NOT NULL,payload_revision INTEGER NOT NULL,
        outcome TEXT NOT NULL,observation TEXT,response_code INTEGER,observed_at TEXT,finished_at TEXT,
        PRIMARY KEY(uid,aid,target_cid,sent));
    INSERT INTO native_edit_attempts(uid,aid,season,ep,target_cid,sent,payload_revision,outcome)
        VALUES(927,22,72,2,988,'synthetic',5,'registered');
    """);
Check(Recover()==0&&ReviewNow()==beforeMissing,"已登记的编辑尝试没有结果时禁止重排");
Fixture("DELETE FROM native_edit_attempts WHERE uid=927 AND aid=22 AND target_cid=988");
int checksOfGrant=0;
Check(db.RequeueMissingRevisions(uid,new HashSet<(long,int)>{(72,2)},directory,_=>++checksOfGrant<3,ct)==0&&
    checksOfGrant==3&&ReviewNow()==beforeMissing,"核对素材后授权变更时拒绝写入");
Check(Recover()==1&&ReviewNow()==(beforeMissing with{Output="",Digest="",OutputCaption=null})&&
    db.NativePosts(uid).Single()==post&&Recover()==0,"同一失败档次只解除一次自动成片绑定，原始回执未变");
draft=await Render(ReviewNow(),first)??throw new Exception("缺件重排后渲染失败");
Check(Count()==1&&draft.Output!=beforeMissing.Output&&File.Exists(draft.Output),"缺件后同档重做，未借用移走的成片");
var again=Cycle();
Check(again.Action==NativeReview.First&&again.Output==""&&Count()==1,"审核状态变化后，授权由最新观察决定");
Check(await Render(again,first,()=>false)==null&&db.NativeReviews(uid).Single()==again,"缓存不能绕过授权");
using(var claimManual=NativeReviewMedia.ClaimRevision(again,NativeReviewMedia.OutputFolder(uid))){
    var manualWorkspace=MediaLibraryPaths.PrepareFolder(Path.Combine(NativeReviewMedia.OutputFolder(uid),"手动"));
    var staged=Path.Combine(manualWorkspace,$"{again.Aid}-{again.Action}-{Guid.NewGuid():N}.mp4");
    var published=Path.Combine(archive,"手动",Path.GetFileName(staged));
    File.Copy(draft.Output,staged);
    var sample=draft with{Output=staged};
    db.RecordCoverBoundary(sample,4);
    var saved=NativeReviewMedia.ArchiveRevision(db,again,sample,staged,published,receipt.SourceHash,ct.ThrowIfCancellationRequested,null);
    Check(!File.Exists(staged)&&saved.Output==published&&ReviewNow().Output==published&&File.Exists(published)&&
        await db.CoverProgrammeAsync(encoder,published,saved.Sha256,ct)==4&&!db.IsManagedRevisionFile(ReviewNow(),published)&&Count()==1,
        "手动修订在对应番剧单独归档，封面边界随文件转移，自动上传不可认领");
}
var manualBefore=ReviewNow();
File.Move(manualBefore.Output,Path.Combine(root,"模拟手动成片移走.mp4"));
Check(Recover()==0&&ReviewNow()==manualBefore,"手动成片缺失不转自动出片");
again=Cycle();
var restored=await Render(again,first);
Check(restored?.Output==draft.Output&&restored.Sha256==draft.Sha256&&Count()==1,"重新打开库并核对同一配方后复用第一档");
var pending=Cycle();
using(var gate=new FileStream(Path.Combine(NativeReviewMedia.OutputFolder(uid),post.Aid+".lock"),
    FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){
    try{await Render(pending,first);throw new Exception("重复领取");}
    catch(IOException){Check(db.NativeReviews(uid).Single()==pending,"复用仍遵守原稿独占锁");}
}
var stamp=File.GetLastWriteTimeUtc(draft.Output);
using(var stream=File.Open(draft.Output,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    stream.Position=stream.Length-1;
    int value=stream.ReadByte();
    stream.Position--;
    stream.WriteByte((byte)(value^1));
}
File.SetLastWriteTimeUtc(draft.Output,stamp);
var fixedDraft=await Render(pending,first)??throw new Exception("损坏后修订失败");
Check(fixedDraft.Output!=draft.Output&&Count()==2,"同长度同时间戳但摘要变化必须重做");
db.RecordCoverBoundary(fixedDraft,1);
var replaced=await Render(Cycle(),first)??throw new Exception("正片边界变化后修订失败");
Check(replaced.Output!=fixedDraft.Output&&Count()==3,"错误封面边界不复用");
File.Move(first,Path.Combine(root,"原片尾.mp4"));
await Clip(first,2,990);
var changed=await Render(Cycle(),first)??throw new Exception("更换片尾后修订失败");
Check(changed.Sha256!=replaced.Sha256&&Count()==4,"同路径同长度片尾换音轨后重做");
Observe(0,"开放浏览");
var repair=Observe(-2,"退回仅自见 · 请修改");
var baseDraft=await Render(repair,quick)??throw new Exception("补档出片失败");
Check(repair.Action==NativeReview.Repair&&baseDraft.Output!=changed.Output&&Count()==5,"曾公开后的短版补档与加长档独立");
for(int i=0;i<3;i++){
    Observe(0,"开放浏览");
    var row=Observe(-4,"锁定");
    var revived=await Render(row,quick);
    Check(revived?.Output==baseDraft.Output&&Count()==5,"公开和锁定交替回读不重复出片");
}
var current=db.NativeReviews(uid).Single();
var media=new ReviewMediaSource(source,receipt.SourceHash,output,receipt.OutputHash,null,null);
var request=NativeReviewMedia.CreateRevisionRequest(db,current,source,quick,baseDraft.Output);
RevisionRecipe Identity(NativeReview row,ReviewMediaSource origin,CutRequest options,long sequence=0)=>
    RevisionRecipe.Create(row,origin,options,encoder,MediaEngine.Hash(quick),post.Sha256,sequence,4);
var identity=Identity(current,media,request);
Check(identity!=Identity(current with{Uid=uid+1},media,request)&&identity!=Identity(current with{Aid=42},media,request)&&
    identity!=Identity(current,media with{SourceDigest=new string('A',64)},request)&&
    identity!=Identity(current,media,request with{Crf=request.Crf+1})&&identity!=Identity(current,media,request,1),
    "账号、稿件、原片、编码参数及同稿编辑序号均参与复用判断");
var sent=db.BeginOriginalEdit(post,current,999,998);
Check(Observe(-2,"退回仅自见 · 请修改")==sent&&await Render(sent,quick)==null&&Count()==5,
    "编辑待核不能被重复观察或缓存解锁");
var historical=new HistoricalTrafficProof(uid,1001,1002,27,5,new string('B',64));
var freshTraffic=historical.OutputPath(dirs.Output,show,2);
var legacyTraffic=MediaLibraryPaths.EpisodePath(historical.Folder(dirs.Output),show,2);
Check(freshTraffic==Path.Combine(archive,"历史限流","1001-1002",Path.GetFileName(output))&&
    (historical with{BeforeCid=1003}).OutputPath(dirs.Output,show,2)!=freshTraffic&&
    !db.IsManagedRevisionFile(current,freshTraffic),"历史限流按番剧和原 CID 分开，普通修订不认领");
Directory.CreateDirectory(Path.GetDirectoryName(legacyTraffic)!);
File.Copy(output,legacyTraffic);
Check(historical.OutputPath(dirs.Output,show,2)==legacyTraffic&&!File.Exists(freshTraffic)&&
    LocalEpisodeRender.Read(source,legacyTraffic,out _,historical)==null&&MediaEngine.Hash(output)==receipt.OutputHash,
    "旧限流成片按原路径保留，未配对的文件没有投稿资格");
Console.WriteLine($"PASS all {checks} review reuse checks");
