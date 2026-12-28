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
Check(hold.RequiresManualCheck&&hold.Receipt==old&&hold.AffectedVersion=="基础版"&&
    hold.ReviewResult=="涉色情退回"&&hold.CheckBlock.Length==0,"换素材名单定位原回执、受影响版本和退回分类");
async Task RefuseUnchecked(string label,string? version=null){
    try{
        await db.ResumeVerifiedHoldAsync(uid,hold,directory,ct,null,version,null);
        throw new Exception("未阻止 "+label);
    }catch(InvalidDataException ex){
        Check(db.PostingHolds(uid).Single()==hold&&db.NativePosts(uid).Single()==old&&ex.Message.Contains("核对"),
            label+" · "+ex.Message);
    }
}
await RefuseUnchecked("换片但未点击核对，不能直接恢复");
var checkedA=await db.InspectPostingHoldAsync(uid,hold,directory,ct);
await db.CheckPostingHoldAsync(uid,hold,directory,ct);
var firstReplacement=Path.Combine(root,"checked-A.mp4");
File.Move(raw,firstReplacement);await Clip(raw,830);
await RefuseUnchecked("兼容调用核验 A 后换 B，不能恢复");
await RefuseUnchecked("显式核验 A 后换 B，不能恢复",checkedA.Version);
File.Delete(raw);File.Move(firstReplacement,raw);
await RefuseUnchecked("核验失败不能继续使用旧调用的隐式授权");
db.SetSeriesSplit(uid,id,100,72,directory,EpisodeSplit.DefaultSeries);
var afterPolicy=db.PostingHolds(uid).Single();
Check(afterPolicy.RequiresManualCheck&&afterPolicy.Policy!=null&&hold.Policy==null,"改用整部分 P 不解除单集换素材停投");
try{
    await db.ResumeVerifiedHoldAsync(uid,afterPolicy,directory,ct,EpisodeSplit.DefaultSeries,checkedA.Version,null);
    throw new Exception("旧核对身份越过整部授权变更");
}catch(InvalidDataException ex){
    Check(ex.Message.Contains("重新核对")&&db.PostingHolds(uid).Single()==afterPolicy,
        "同一新文件但整部授权已变化，必须重新核验");
}
db.SetSeriesSplit(uid,id,100,72,directory,null);
hold=db.PostingHolds(uid).Single();
await db.CheckPostingHoldAsync(uid,hold,directory,ct);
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

// A missing archive with no historical input is a different recovery path.
// Exercise it with a second accepted receipt and no original output file.
const long removedOwner=110;
var missing=Accept(removedOwner,41,new string('A',64));
await Task.Delay(5,ct);
var empty=Fixture(missing) with{Videos=[]};
db.ObserveReviews(removedOwner,empty);
Check(db.PostingHolds(removedOwner).Length==0,"目录暂时缺稿不等于已确认移除");
db.ObserveReviews(removedOwner,empty,missing);
db.SetPermission(id,"upload",false);
PostingHold RemovedHold()=>db.PostingHolds(removedOwner).Single();
async Task RejectRecovery(CreatorDirectory view,string message,string reason=""){
    var selection=RemovedHold();
    try{await db.ResumePostingHoldAsync(removedOwner,selection,view,ct);throw new Exception("误放行 "+message);}
    catch(InvalidDataException e){Check(e.Message.Contains(reason)&&RemovedHold()==selection,message+" · "+e.Message);}
}
Check(RemovedHold() is {RemovedOriginal:true,SeriesEnabled:false} inactive&&inactive.Reason.Contains("关闭"),
    "已确认移除的稿件显示投稿关闭原因");
await RejectRecovery(empty,"关闭的投稿开关不会被换源开启","开关已关闭");
db.SetPermission(id,"upload",true);
await RejectRecovery(empty with{Captured=DateTimeOffset.UtcNow.AddHours(-1)},"目录过期不能恢复");
await RejectRecovery(Fixture(missing,"普通退回"),"原稿再次出现不能按移除后换源");
await RejectRecovery(empty with{Videos=[new(43,"BV0000000043","『星港』第2话【中文字幕】",-1,"审核中")]},
    "同集不同标题在途稿阻断换源","同集");
await RejectRecovery(empty with{Videos=[new(44,"BV0000000044",title,0,"已公开")]},
    "同集公开稿阻断换源","同集");
var heldInput=Path.Combine(root,"reserved-source.mp4");
var heldRender=Path.Combine(root,"reserved-render.mp4");
File.Move(raw,heldInput);File.Move(output,heldRender);
await RejectRecovery(empty,"缺原片准确指出集号和预期路径","第 2 集缺少唯一可用原片");
File.Copy(replacement,raw);
var selected=RemovedHold();
Check((await db.CheckPostingHoldAsync(removedOwner,selected,empty,ct)).Contains("替换原片")&&RemovedHold()==selected,
    "无原始成片时可核对替换文件，单纯核对不恢复");
await db.ResumePostingHoldAsync(removedOwner,selected,empty,ct);
db.ObserveReviews(removedOwner,empty);
var detached=db.NativeReviews(removedOwner).Single();
var detachedProof=db.FindReviewMedia(detached,ct);
Check(detached.RestoredRemoval&&detached.RemovedSource?.SubmittedDigest==missing.Sha256&&
    detached.Input?.Digest==changed.Digest&&detachedProof is {Output:"",OutputDigest:""}&&
    await db.VerifyReviewMedia(detachedProof,encoder,ct)&&!File.Exists(output),"换源独立登记新指纹，不假造旧原片和旧成片");
Check(!Store.AutomaticReview(detached,Fixture(missing,"原稿重新出现"))&&
    !Store.AutomaticReview(detached,empty with{Videos=[new(45,"BV0000000045",title,-1,"审核中")]}),
    "确认后原稿恢复可见或同集新增时不自动投稿");
var newClip=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,detached,empty,basic,null,ct,()=>true);
var permit=NativeAutoSlot.Arm(db,removedOwner,null,false,DateTimeOffset.UtcNow);
var ready=db.ManagedRevisions(removedOwner,permit,empty);
Check(newClip!=null&&ready is [{Revision:{RestoredRemoval:true} recovered}]&&
    recovered.Output==newClip.Output&&recovered.Input?.Digest==changed.Digest&&db.NativePosts(removedOwner).Single()==missing,
    "真实 NVENC 换源出片进入可执行修订队列，未写入模拟受理");
var accepted=Accept(removedOwner,42,newClip!.Sha256,ready.Single().Revision);
db.ObserveReviews(removedOwner,Fixture(accepted,"普通退回"));
var followup=db.NativeReviews(removedOwner).Single(r=>r.Aid==accepted.Aid);
Check(followup.Attempt==0&&followup.Action==NativeReview.First&&
    db.FindReviewMedia(followup,ct)?.SourceDigest==changed.Digest,"模拟换源稿受理后退回可沿用授权新原片");
foreach(var (account,stage) in new[]{(111L,"已公开入集并核序"),(112L,"等待排序"),(113L,"排序待核"),(114L,"入集待核"),(115L,"提交待核")}){
    var archive=db.AdvancePost(Accept(account,account+100,new string('B',64)),stage);
    await Task.Delay(5,ct);
    var fresh=empty with{Captured=DateTimeOffset.UtcNow};
    db.ObserveReviews(account,fresh,archive,true);
    var priorHold=db.PostingHolds(account).Single();
    if(stage=="提交待核"){
        try{await db.ResumePostingHoldAsync(account,priorHold,fresh,ct);throw new Exception("误放行未确认提交");}
        catch(InvalidDataException){Check(db.PostingHolds(account).Single()==priorHold,"已确认移除也不能覆盖提交待核的旧稿");}
        continue;
    }
    await db.ResumePostingHoldAsync(account,priorHold,fresh,ct);
    db.ObserveReviews(account,fresh);
    var resumed=db.NativeReviews(account).Single();
    Check(resumed is {RestoredRemoval:true,PreviouslyPublic:true,Passed:false}&&
        db.NativePosts(account).Single()==archive&&db.FindReviewMedia(resumed,ct)?.SourceDigest==changed.Digest,
        "明确移除后保留原始公开阶段与换源授权 · "+stage);
    db.ObserveReviews(account,Fixture(archive) with{Videos=[new(archive.Aid,archive.Bvid,archive.Title,0,"公开")]});
    Check(db.NativeReviews(account).Single() is {Passed:true,Action:NativeReview.Public,RemovedSource:null},
        "原稿重新公开即撤回未执行的换源意图 · "+stage);
}
// A public predecessor is proof of provenance, never a failed attempt.
const long publicOwner=116;
var published=db.AdvancePost(Accept(publicOwner,301,new string('C',64)),"已公开入集并核序");
await Task.Delay(5,ct);
var vacant=empty with{Captured=DateTimeOffset.UtcNow};
db.ObserveReviews(publicOwner,vacant,published,true);
await db.ResumePostingHoldAsync(publicOwner,db.PostingHolds(publicOwner).Single(),vacant,ct);
var recoveredRound=db.NativeReviews(publicOwner).Single();
for(int attempt=0;attempt<6;attempt++){
    string digest=(310+attempt).ToString("X64");
    db.SaveRevision(recoveredRound,new CutResult(Path.Combine(root,$"synthetic-{attempt}.mp4"),digest,null!){
        Source=raw,SourceWidth=1920,SourceHeight=1080},changed.Digest);
    var prepared=db.NativeReviews(publicOwner).Single(x=>x.Aid==recoveredRound.Aid);
    var acceptedRound=Accept(publicOwner,310+attempt,digest,prepared);
    db.ObserveReviews(publicOwner,Fixture(acceptedRound,"普通退回"));
    recoveredRound=db.NativeReviews(publicOwner).Single(x=>x.Aid==acceptedRound.Aid);
    string expected=(attempt%3) switch{0=>NativeReview.First,1=>NativeReview.Second,_=>NativeReview.Repair};
    Check(recoveredRound.Action==expected&&recoveredRound.Attempt==attempt%3&&recoveredRound.HadPublicReceipt&&
        recoveredRound.CanSubmitRevision&&db.FindReviewMedia(recoveredRound,ct)?.SourceDigest==changed.Digest&&
        db.PostingHolds(publicOwner).Length==0,
        $"曾公开且已移除的原稿始终沿用授权新片，第 {attempt/3+1} 轮 · "+expected);
}
foreach(var path in new[]{backup,replacement,heldInput,heldRender,raw,basic,first,result!.Output,extended!.Output,newClip.Output}){
    if(!Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("隔离测试路径无效。");
    MediaEngine.RejectLinks(path);
    File.Delete(path);
}
