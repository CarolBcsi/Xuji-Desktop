using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!OperatingSystem.IsWindows()||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("仅允许在 E 盘隔离临时目录中执行。");
var root=Directory.CreateTempSubdirectory("Xuji-ApprovedParts-").FullName;
MediaEngine.RejectLinks(root);
RuntimePaths.TestDirectory=root;
using var db=new Store(RuntimePaths.Database);
using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
sql.Open();
void Run(string command,params object[] args){
    using var q=sql.CreateCommand();
    q.CommandText=command;
    for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$"+i,args[i]);
    q.ExecuteNonQuery();
}
int checks=0;
void Check(bool success,string test){
    if(!success)throw new Exception(test);
    Console.WriteLine($"PASS {++checks} {test}");
}
const long uid=927;
const string title="星港",show="90312",name="第2话『星港』【简中字幕】",bv="BV0000000022";
db.UpsertLibraryShow(show,title,title,[],"72");
db.SaveBangumiCalendar([new(100,title,title,3,2026)]);
db.BindBangumi(show,100);
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
var paths=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"成片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),paths);
string Write(string path,int fill){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path,Enumerable.Repeat((byte)fill,16384).ToArray());
    return path;
}
string raw=Write(MediaLibraryPaths.EpisodePath(paths.Download,title,2),90);
string backup=Write(raw+".backup",91);
var managed=NativeReviewMedia.OutputFolder(uid);
var folder=Path.Combine(managed,$"0-分P-{Guid.NewGuid():N}");
var other=Write(Path.Combine(managed,$"0-分P-{Guid.NewGuid():N}","P001.mp4"),15);
EpisodePart Part(int i){
    string path=Write(Path.Combine(folder,$"P{i:D3}.mp4"),i);
    return new(i,$"第 {i} 部分",path,MediaEngine.Hash(path),(i-1)*60,60){EncodedSeconds=60,UploadedCid=600000+i};
}
EpisodePart[] parts=[Part(1),Part(2)];
var recipe=new EpisodeSplit(1,AutoTailKind.Quick){NoTail=true};
var policy=Guid.NewGuid();
var round=new NativeSeriesRound(policy,show,100,1,raw,MediaEngine.Hash(raw),recipe,0,parts[0].Sha256,"[600001,600002]");
var post=new NativePost(uid,72,2,name,parts[0].Sha256,22,bv,"已受理",DateTimeOffset.UtcNow.AddMinutes(-3));
var waiting=new NativeReview(uid,72,2,22,bv,name,0,false,"待回查","审核中"){SeriesRound=round};
_=db.NativePosts(uid);
_=db.NativeReviews(uid);
Run("""
    CREATE TABLE native_part_manifest(uid INTEGER,season INTEGER,head INTEGER,digest TEXT,episodes TEXT,parts TEXT,original TEXT);
    CREATE TABLE native_series_part_claim(uid INTEGER,season INTEGER,ep INTEGER,digest TEXT,token TEXT,origin TEXT);
    CREATE TABLE native_series_split_policy(uid INTEGER,season INTEGER,show_id TEXT,subject INTEGER,enabled INTEGER,recipe TEXT,token TEXT);
    CREATE TABLE native_part_checkpoint(uid INTEGER,season INTEGER,ep INTEGER,expires INTEGER);
    CREATE TABLE asset_origin(folder TEXT PRIMARY KEY,source TEXT,snapshot TEXT);
    INSERT INTO native_series_split_policy VALUES(927,72,'90312',100,1,$0,$1);
    INSERT INTO native_series_part_claim VALUES(927,72,2,$2,$1,$3);
    INSERT INTO native_part_manifest VALUES(927,72,2,$2,'[2]',$4,$3);
    INSERT INTO native_posts VALUES(927,72,2,$5,$2,22,'BV0000000022','已受理',$6);
    INSERT INTO native_reviews VALUES(1,927,72,2,22,$7);
    """,JsonSerializer.Serialize(recipe),policy.ToString("N"),post.Sha256,new string('B',64),
        JsonSerializer.Serialize(parts),name,post.Updated.ToString("O"),JsonSerializer.Serialize(waiting));
CreatorDirectory State(int state,string reason)=>new(DateTimeOffset.UtcNow,[new(22,bv,name,state,reason)],[new(72,title,0,1,[22],true)],1);
ReviewCacheSweep Sweep(bool apply=true,int limit=300)=>db.SweepApprovedPartCache(uid,apply,CancellationToken.None,limit);
bool Intact()=>parts.All(p=>File.Exists(p.File));
void Change(NativeReview review)=>Run("UPDATE native_reviews SET record=$0",JsonSerializer.Serialize(review));
Check(Sweep().Files==0&&Intact(),"待审仅保留");
db.ObserveReviews(uid,State(0,"开放浏览"));
var approved=db.NativeReviews(uid).Single();
Check(approved.Passed&&approved.Action==NativeReview.Public&&approved.SeriesRound==round,"真实审核状态转换及 CID 证据");
var preview=Sweep(false);
Check(preview is {Files:0,Bytes:0,Archived:2}&&Intact(),"预览唯一一组只归档，不计释放 · "+preview);
Check(db.SweepApprovedPartCache(uid+1,true,default).Files==0&&Sweep(true,1).Files==0&&Intact(),"跨账号与数量上限不拆组");
Run("INSERT INTO native_part_checkpoint VALUES(927,72,2,$0)",DateTimeOffset.UtcNow.AddHours(1).UtcTicks);
Check(Sweep().Files==0&&Intact(),"活跃续传断点保留");
Run("UPDATE native_part_checkpoint SET expires=0");
Run("INSERT INTO asset_origin VALUES('副本',$0,'')",parts[1].File);
Check(Sweep().Files==0&&Intact(),"其他资产单独引用第二 P 也整组保留");
Run("UPDATE asset_origin SET source=''");
Change(approved with{SeriesRound=round with{Cids="[600002,600001]"}});
Check(Sweep().Files==0&&Intact(),"回执 CID 错序保留");
Change(approved with{Reason="稿件流量受影响"});
Check(Sweep().Files==0&&Intact(),"已公开但仍限流保留");
Change(approved with{PendingEdit=new(98765,DateTimeOffset.UtcNow)});
Check(Sweep().Files==0&&Intact(),"待核编辑保留");
Change(approved);
using(var held=File.OpenRead(parts[1].File))Check(Sweep().Files==0&&Intact(),"读者占用任一 P 时不删除整组");
Write(parts[1].File,75);
Check(Sweep() is {Files:0,UnverifiedFiles:2}&&Intact(),"第二 P 字节变化保留整组");
Write(parts[1].File,2);
Write(raw,77);
Check(Sweep().Files==0&&Intact(),"原片已人工替换时保留既有缓存");
Write(raw,90);
var loc=db.PartDestination(uid,72,2);
var archived=parts.Select(p=>Path.Combine(loc.Root,Path.GetFileName(folder),Path.GetFileName(p.File))).ToArray();
var moved=Sweep();
Check(moved is {Files:0,Archived:2,Bytes:0}&&parts.All(p=>!File.Exists(p.File))&&
    archived.Zip(parts).All(p=>MediaEngine.Hash(p.First)==p.Second.Sha256),"通过后只归档唯一组，未虚报释放空间 · "+moved);
Check(Sweep().Files==0&&File.Exists(other)&&File.Exists(raw)&&File.Exists(backup),"重复运行幂等，未确认组、原片和备份都保留");
Check(db.NativePosts(uid).Single()==post&&db.NativeReviews(uid).Single()==approved&&
    db.PriorSeriesParts(post,approved)?.SequenceEqual(parts)==true,"保留原始回执和 CID 顺序，回读不依赖已清的文件");
db.ObserveReviews(uid,State(-2,"退回仅自见 · 稿件中发现问题。"));
var returned=db.NativeReviews(uid).Single();
Check(returned.SeriesRound==round&&returned.NewSplitSubmission&&returned.NextAttempt==0&&returned.Split?.NoTail==true&&
    returned.Input?.File==raw&&db.PriorSeriesParts(post,returned)?.SequenceEqual(parts)==true,"已通过的分 P 再退回保留旧稿回执，另投不加长基础版");
string edited=Path.Combine(managed,$"22-分P-{Guid.NewGuid():N}");
var next=parts.Select(p=>{
    string path=Write(Path.Combine(edited,$"P{p.Number:D3}.mp4"),p.Number+25);
    return p with{File=path,Sha256=MediaEngine.Hash(path),EncodedSeconds=60,UploadedCid=0};
}).ToArray();
next=await db.PublishParts(loc,edited,next,raw,round.SourceHash,returned.Split!,()=>{},default);
Check(next.All(p=>File.Exists(p.File)&&Path.GetDirectoryName(Path.GetDirectoryName(p.File))==loc.Root)&&
    !Directory.Exists(edited),"新组从工作区移至正式成片后才交接");
db.SavePartRevision(returned,new(next[0].File,next[0].Sha256,new(60,1920,1080,true,"yuv420p")){
    Source=raw,SourceWidth=1920,SourceHeight=1080},round.SourceHash,next);
var ready=db.NativeReviews(uid).Single();
long[] ids=[810001,810002];
var pending=db.BeginOriginalEdit(post,ready,ids[0],parts[0].UploadedCid,ids,parts.Select(p=>p.UploadedCid).ToArray());
var sent=db.FinishOriginalEdit(pending,NativeEditOutcome.Submitted);
Check(Sweep().Files==0&&next.All(p=>File.Exists(p.File)),"新档编辑发送待核不释放");
var read=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
    archive=new{mid=uid,aid=post.Aid,bvid=bv,title=name,state=-1,state_desc="审核中",tid=27,copyright=1,season_id=post.Collection},
    videos=ids.Select((cid,i)=>new{cid,page=i+1,mid=uid,aid=post.Aid,bvid=bv})
}),uid,post);
Check(db.MatchOriginalEdit(post,sent,read)&&Sweep().Files==0,"编辑已核 CID 但还未通过仍保留");
db.ObserveReviews(uid,State(0,"开放浏览"));
var active=db.NativePosts(uid).Single();
var superseded=Sweep();
Check(superseded.Files==2&&next.All(p=>File.Exists(p.File))&&archived.All(f=>!File.Exists(f))&&active.Aid==post.Aid&&
    db.PriorSeriesParts(active,db.NativeReviews(uid).Single())!.Select(p=>p.UploadedCid).SequenceEqual(ids),
    "同 AID 换 P 通过后仅保留最新完整正式组和两轮回执 · "+superseded);
db.SetPermission(show,"tracking",false);
await Store.ProcessTrackingCleanupAsync(RuntimePaths.Database,default);
Check(next.All(p=>!File.Exists(p.File))&&File.Exists(raw)&&File.Exists(backup)&&File.Exists(other)&&
    db.PriorSeriesParts(active,db.NativeReviews(uid).Single())!.Select(p=>p.UploadedCid).SequenceEqual(ids),
    "取消追踪清理已登记分 P 成片，保留无下载凭据的人工原片、备份、其他组和平台回执");
Console.WriteLine($"通过 {checks} 项 · {root}");
