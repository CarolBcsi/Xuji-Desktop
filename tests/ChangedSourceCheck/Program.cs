using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args.Length!=1||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("请指定 FFmpeg 和 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Changed-").FullName;
MediaEngine.RejectLinks(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("模拟资料");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timeout.Token;
string encoder=Path.GetFullPath(args[0]);
int count=0;
void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
async Task Clip(string path,int hz,bool hd=true){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",
        hd?"testsrc2=size=1920x1080:rate=24":"testsrc2=size=1280x720:rate=24","-f","lavfi","-i",
        $"sine=frequency={hz}:sample_rate=48000","-t","3",..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
}
const string show="星港",id="90312",title="第2话『星港』【简中字幕】";
const long uid=99;
var dirs=new MediaFolders(Folder("原片"),Folder("初片"));
string raw=MediaLibraryPaths.EpisodePath(dirs.Download,show,2);
string output=MediaLibraryPaths.EpisodePath(dirs.Output,show,2);
string basic=Path.Combine(root,"快速上传.mp4"),first=Path.Combine(root,"审核.mp4");
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(encoder);
db.UpsertLibraryShow(id,show,show,[],"72");
db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
db.BindBangumi(id,100);
foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(id,permission,true);
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),dirs);
await Clip(raw,450);await Clip(basic,500);await Clip(first,620);
var receipt=await LocalEpisodeRender.PrepareAsync(raw,output,encoder,basic,null,ct,ct.ThrowIfCancellationRequested);
NativePost Accept(long account,long aid,string digest,NativeReview? prior=null){
    var p=new NativePost(account,72,2,title,digest,0,"","传输中",DateTimeOffset.UtcNow);
    var link=prior==null?null:db.ReplacementOrigin(prior,db.Shows().Single(),100);
    db.ClaimPost(p,prior);
    return db.AdvancePost(p,"已受理",aid,$"BV{aid:D10}",prior,link);
}
CreatorDirectory Fixture(NativePost p,string reason="涉嫌色情")=>new(DateTimeOffset.UtcNow,
    [new(p.Aid,p.Bvid,p.Title,-2,reason)],[new(72,"星港",0,0,[],true)],1);
var old=Accept(uid,21,receipt.OutputHash);
var directory=Fixture(old);
db.ObserveReviews(uid,directory);
var row=db.NativeReviews(uid).Single();
Check(row.Action==NativeReview.SexualHold,"停投记录来自实际审核分类");
async Task Denied(NativeReview review,string label){
    try{await db.ChangedEpisodeSourceAsync(review,ct);throw new Exception("误放行 "+label);}
    catch(InvalidDataException ex){Check(true,label+" · "+ex.Message);}
}
await Denied(row,"未替换原片不能解除指定停投");
await Denied(row with{Episode=3},"拒绝伪造集号");
await Denied(row with{Uid=21},"拒绝其他账号");
var normal=Accept(100,22,receipt.OutputHash);
var stopped=db.NativeReviews(100).Single() with{Action=NativeReview.Stop,Attempt=3,Reason="普通退回"};
using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
    sql.Open();using var cmd=sql.CreateCommand();
    cmd.CommandText="UPDATE native_reviews SET record=$0 WHERE uid=100 AND aid=22";
    cmd.Parameters.AddWithValue("$0",JsonSerializer.Serialize(stopped));cmd.ExecuteNonQuery();
}
var same=await db.ChangedEpisodeSourceAsync(stopped,ct);
Check(!same.Changed&&same.File==raw&&same.Digest==receipt.SourceHash,"普通停投可核验后沿用原片");
await db.ResumePostingHoldAsync(100,db.PostingHolds(100).Single(),Fixture(normal,"普通退回"),ct);
Check(db.FindReviewMedia(db.NativeReviews(100).Single(),ct)?.SourceDigest==same.Digest,
    "普通停投可经明确授权沿用原片");
var backup=Path.Combine(root,"original.mp4");
File.Move(raw,backup);
await Denied(row,"原片缺失");
await Clip(raw,400,false);
await Denied(row,"拒绝低清原片");
File.Delete(raw);await Clip(raw,700);
var other=MediaLibraryPaths.EpisodePath(dirs.Download,show,3);
File.Copy(raw,other);
await Denied(row,"拒绝复用其他集");
File.Delete(other);
var changed=await db.ChangedEpisodeSourceAsync(row,ct);
Check(changed.Changed&&changed.Digest==MediaEngine.Hash(raw)&&changed.File==raw,"定位同一集并核验不同的原片");
Check(LocalEpisodeRender.Read(raw,output)==null,"原始排片验收仍拒绝替换后的原片");
var hold=db.PostingHolds(uid).Single();
await db.ResumePostingHoldAsync(uid,hold,directory,ct);
var restored=db.NativeReviews(uid).Single();
var source=db.FindReviewMedia(restored,ct);
Check(source!=null&&source.SourceDigest==changed.Digest&&await db.VerifyReviewMedia(source,encoder,ct),"授权后固定新原片摘要");
string replacement=Path.Combine(root,"replacement.mp4");
File.Move(raw,replacement);File.Copy(backup,raw);
try{await db.VerifyReviewMedia(source!,encoder,ct);throw new Exception("确认后文件被换回");}
catch(InvalidDataException){Check(true,"确认后变更原片被拒绝");}
File.Delete(raw);File.Move(replacement,raw);
var result=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,restored,directory,basic,null,ct,()=>true);
Check(result!=null&&result.Output!=output&&File.Exists(result.Output)&&MediaEngine.Hash(output)==receipt.OutputHash,
    "实测 NVENC 快速出片使用新路径并保留旧成片");
restored=db.NativeReviews(uid).Single();
Check(restored.Input?.Digest==changed.Digest&&restored.Input.Width==1920&&restored.Input.Height==1080,"出片后保存实测尺寸和源摘要");
var next=Accept(uid,23,restored.Digest,restored);
var again=Fixture(next,"片头需复核");
db.ObserveReviews(uid,again);
var review=db.NativeReviews(uid).Single(x=>x.Aid==next.Aid);
Check(review.Action==NativeReview.First&&db.FindReviewMedia(review,ct)?.SourceDigest==changed.Digest,
    "新一轮审核能按关联回执找回同一份新原片");
var extended=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,review,again,first,null,ct,()=>true);
Check(extended!=null&&extended.Output!=output&&extended.Output!=result!.Output&&File.Exists(extended.Output)&&
    db.NativeReviews(uid).Single(x=>x.Aid==next.Aid).Input?.Digest==changed.Digest,"实测下一轮 NVENC 修订延用新原片并另存");
db.ObserveReviews(uid,Fixture(next));
var later=db.NativeReviews(uid).Single(x=>x.Aid==next.Aid);
await Denied(later,"再停后不能继续用同一份原片");
File.Move(raw,replacement);File.Copy(backup,raw);
await Denied(later,"不能回退更早一轮的已用原片");
Check(MediaEngine.Hash(output)==receipt.OutputHash&&MediaEngine.Hash(backup)==receipt.SourceHash&&
    MediaEngine.Hash(replacement)==changed.Digest,"测试全程原始文件及初片摘要保持不变");
foreach(var path in new[]{backup,replacement,output,raw,basic,first,result!.Output,extended!.Output}){
    if(!Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("隔离测试路径无效。");
    MediaEngine.RejectLinks(path);
    File.Delete(path);
}
