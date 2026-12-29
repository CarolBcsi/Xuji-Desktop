using System.Security.Cryptography;
using Xuji.Core;

if(args.Length!=0||!OperatingSystem.IsWindows()||
   !Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("仅在 E 盘的隔离临时目录运行。");
var root=Directory.CreateTempSubdirectory("Xuji-ReviewCache-").FullName;
MediaEngine.RejectLinks(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("模拟库");
using var db=new Store(RuntimePaths.Database);
var folders=new MediaFolders(Folder("原片"),Folder("成片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
const long uid=628;
var cache=Directory.CreateDirectory(NativeReviewMedia.OutputFolder(uid)).FullName;
var original=Path.Combine(folders.Download,"原片.mp4");
File.WriteAllBytes(original,"synthetic source"u8.ToArray());
var sourceHash=MediaEngine.Hash(original);
int count=0;
void Check(bool yes,string name){
    if(!yes)throw new Exception(name);
    Console.WriteLine($"PASS {++count} {name}");
}
ReviewCacheSweep Sweep(bool write=false,int limit=300,IProgress<string>? progress=null)=>
    db.SweepReviewCache(uid,write,CancellationToken.None,limit,progress);
string Bv(long aid)=>$"BV{aid:D10}";
NativePost Post(long aid)=>db.NativePosts(uid).Single(p=>p.Aid==aid);
NativeReview Review(long aid)=>db.NativeReviews(uid).Single(r=>r.Aid==aid);
void Observe(long aid,int state){
    var p=Post(aid);
    var reason=state switch{0=>"开放浏览",-2=>"退回仅自见 · 请修改",_=>"审核中"};
    db.ObserveReviews(uid,new CreatorDirectory(DateTimeOffset.UtcNow,
        [new(aid,p.Bvid,p.Title,state,reason)],[new(72,"测试",0,0,[],true)],1),checkedAids:new HashSet<long>{aid});
}
NativeReview Render(int id,bool boundary=true){
    var claim=new NativePost(uid,72,id,$"第{id}话『测试』",id.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(claim);
    db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",id,Bv(id));
    Observe(id,-2);
    var row=Review(id);
    var file=Path.Combine(cache,$"{id}-{row.Action}-{Guid.NewGuid():N}.mp4");
    File.WriteAllBytes(file,Enumerable.Repeat((byte)id,4096).ToArray());
    var result=new CutResult(file,MediaEngine.Hash(file),new MediaInfo(120,1920,1080,true,"yuv420p")){
        Source=original,SourceWidth=1920,SourceHeight=1080};
    if(boundary)db.RecordCoverBoundary(result,60);
    db.SaveRevision(row,result,sourceHash);
    return Review(id);
}
NativeReview Send(NativeReview row){
    var pending=db.BeginOriginalEdit(Post(row.Aid),row,8000+row.Aid,7000+row.Aid);
    return db.FinishOriginalEdit(pending,NativeEditOutcome.Submitted);
}
void Confirm(NativeReview row){
    var read=new NativeArchiveReadback(uid,row.Aid,row.Bvid,row.Title,-30,"审核中","",1,120,8000+row.Aid,
        1,1,false,true){OwnerConfirmed=true};
    if(!db.MatchOriginalEdit(Post(row.Aid),row,read))throw new Exception("隔离原稿回读失败");
}
var ready=Render(11);
Check(Sweep(true).Files==0&&File.Exists(ready.Output),"出片在队列中，保留");
var sent=Send(ready);
Check(Sweep(true).Files==0&&File.Exists(ready.Output),"已受理尚未核对新 CID，保留");
CreatorDirectory Snapshot(NativeReview row,DateTimeOffset at,int state,string reason)=>
    new(at,[new(row.Aid,row.Bvid,row.Title,state,reason)],[new(row.Collection,"测试",0,0,[],true)],1);
var oldReturn=Snapshot(sent,DateTimeOffset.UtcNow.AddSeconds(-1),-2,"退回仅自见 · 请修改");
Confirm(sent);
Check(Sweep(true).Files==0&&File.Exists(ready.Output),"新 CID 回读成功但待审，保留");
var underReview=Review(11);
void PreserveNewEdit(CreatorDirectory view,string reason,bool focused=false){
    db.ObserveReviews(uid,view,checkedAids:focused?new HashSet<long>{11}:null);
    var sweep=Sweep(true);
    Check(Review(11)==underReview&&sweep is {Files:0,Archived:0,Rejected:0}&&File.Exists(ready.Output),reason);
}
PreserveNewEdit(oldReturn,"换源前的同名退回目录不能作废新 CID 的成片");
PreserveNewEdit(oldReturn,"只有定点名单而没有新读证据同样不回写",true);
PreserveNewEdit(Snapshot(sent,oldReturn.Captured,0,"开放浏览"),"旧目录中的公开状态也不能归档新 CID");
PreserveNewEdit(Snapshot(sent,DateTimeOffset.UtcNow,-2,"退回仅自见 · 正在复审中"),"退回和审核中的混合状态不能清理");
PreserveNewEdit(Snapshot(sent,DateTimeOffset.UtcNow,0,"开放浏览 · 修改内容待审核"),"旧稿仍公开而新内容待审核时不归档");
// Adopt an isolated focused read. Its own clock can advance while the full
// directory remains older than the edit. No account or service is contacted.
using(var focus=new NativeCreator(new OfflineOnly(),new OfflineOnly())){
    var account=new NativeIdentity(uid,"fixture");
    var type=typeof(NativeCreator);
    type.GetProperty(nameof(NativeCreator.Account))!.SetValue(focus,account);
    type.GetProperty(nameof(NativeCreator.Directory))!.SetValue(focus,oldReturn);
    var owner=type.GetField("prefetchOwner",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(focus)!;
    var detail=new NativeDetail(11,sent.Bvid,sent.Title,0,"开放浏览","",null,"",null,120,null,null,null,1,null,null,"");
    var patch=new NativeDirectoryPrefetch(owner,account,oldReturn,oldReturn,
        Snapshot(sent,oldReturn.Captured,0,"开放浏览"),DateTimeOffset.UtcNow,default,
        new(){[11]=(detail,72,1)},new(){[72]=new(72,"测试",0,[],null)},[],"");
    if(!focus.AdoptPrefetch(patch,default))throw new Exception("模拟定点目录未被接收");
    var fresh=focus.Directory!;
    db.ObserveReviews(uid,fresh,checkedAids:new HashSet<long>{11},reader:focus);
    Check(fresh.Captured==oldReturn.Captured&&Review(11) is {Action:NativeReview.Public,Passed:true},
        "新核实的本账号单稿及所属合集可独立更新，无需全量刷新");
    db.ObserveReviews(uid,oldReturn,checkedAids:new HashSet<long>{11},reader:focus);
    Check(Review(11) is {Action:NativeReview.Public,Passed:true},"旧目录不能借用其他快照的定点核验结果");
}
Observe(11,0);
var preview=Sweep();
Check(preview is {Files:0,Archived:1,Bytes:0}&&File.Exists(ready.Output),"通过后只预览，不修改文件");
Check(db.SweepReviewCache(uid+1,true,CancellationToken.None).Files==0&&File.Exists(ready.Output),"账号隔离");
using(var pin=File.OpenRead(ready.Output))
    Check(Sweep(true).Files==0&&File.Exists(ready.Output),"其他读者仍在使用，保留");
using(var gate=new FileStream(Path.Combine(cache,"11.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose))
    Check(Sweep(true).Files==0&&File.Exists(ready.Output),"渲染锁生效，保留");
var bytes=File.ReadAllBytes(ready.Output);
File.WriteAllBytes(ready.Output,new byte[bytes.Length]);
Check(Sweep().Archived==1&&Sweep(true).Archived==0&&File.Exists(ready.Output),"预览不读媒体，执行拦截同大小内容变化");
File.WriteAllBytes(ready.Output,bytes);
var passed=Review(11);
var accepted=Post(11);
var retained=Path.Combine(folders.Output,"合集72","已通过",uid.ToString(),"第11集",Path.GetFileName(ready.Output));
Check(Sweep(true) is {Files:0,Archived:1,Bytes:0}&&!File.Exists(ready.Output)&&File.Exists(retained)&&MediaEngine.Hash(retained)==ready.Digest&&Review(11)==passed&&Post(11)==accepted,
    "只有加长版通过，移入成片目录，保留凭据且不虚报释放量");
Check(Sweep(true).Files==0,"再次清理不重复统计");
var orphan=Path.Combine(cache,$"11-{NativeReview.First}-{Guid.NewGuid():N}.mp4");
File.WriteAllBytes(orphan,bytes);
db.RecordCoverBoundary(new(orphan,MediaEngine.Hash(orphan),new(120,1920,1080,true,"yuv420p")),60);
var manual=Directory.CreateDirectory(Path.Combine(cache,"手动")).FullName;
var protectedFile=Path.Combine(manual,Path.GetFileName(ready.Output));
File.WriteAllBytes(protectedFile,bytes);
var missing=Render(12,false);
Confirm(Send(missing));
Observe(12,0);
Check(Sweep(true) is {Files:0,UnverifiedFiles:2}&&File.Exists(orphan)&&File.Exists(missing.Output)&&File.Exists(protectedFile),
    "同摘要孤儿、无出片凭据和手动成片不会自动删除");
var rejected=Render(13);
Confirm(Send(rejected));
Observe(13,-2);
Check(Sweep(true).Rejected==1&&!File.Exists(rejected.Output)&&Review(13).Action==NativeReview.Second,"明确退回且进入下一档，仅清理已失效的上档副本");
var revoked=Render(14);
Confirm(Send(revoked));
Observe(14,0);
var changed=false;
var changedSweep=Sweep(true,progress:new InlineProgress(text=>{
    if(!changed&&text.StartsWith("正在校验第")){changed=true;Observe(14,-2);}
}));
Check(changed&&changedSweep.Files==0&&File.Exists(revoked.Output),"校验过程中由通过转为退回，提交前再次核对");
var predecessor=Render(15);
var replacement=new NativePost(uid,72,15,predecessor.Title,predecessor.Digest,0,"","传输中",DateTimeOffset.UtcNow);
db.ClaimPost(replacement,predecessor);
Check(Sweep(true).Files==0&&File.Exists(predecessor.Output),"另投稿传输中，保留可恢复的前驱");
var awaiting=db.AdvancePost(replacement,"提交待核");
Check(Sweep(true).Files==0&&File.Exists(predecessor.Output),"另投提交待核，保留");
db.AdvancePost(awaiting,"已受理",115,Bv(115),predecessor,new("test",345,1,72,15,15,Bv(15)){EditUnavailable=true});
Check(Sweep(true).Files==0&&File.Exists(predecessor.Output),"另投已受理尚未通过，保留");
Observe(115,0);
var another=Render(16);
Confirm(Send(another));
Observe(16,0);
Check(Sweep().Archived==2&&Sweep(true,1).Archived==1&&Sweep(true).Archived==1&&
    !File.Exists(another.Output)&&!File.Exists(predecessor.Output),"明确另投完成并通过后可归档，分批上限生效");
Check(MediaEngine.Hash(original)==sourceHash&&File.Exists(orphan)&&File.Exists(protectedFile)&&
    !File.Exists(rejected.Output)&&File.Exists(revoked.Output)&&File.Exists(retained),"原片、手动文件、已归档的通过稿和未经确认的旧版不受影响");
try{
    db.SweepReviewCache(uid,true,new CancellationToken(true));
    throw new Exception("取消未生效");
}catch(OperationCanceledException){Check(true,"尊重清理取消");}

var live=Render(41);
string Twin(bool proof=true){
    var output=Path.Combine(cache,$"41-{live.Action}-{Guid.NewGuid():N}.mp4");
    File.Copy(live.Output,output);
    if(proof)db.RecordCoverBoundary(new CutResult(output,live.Digest,new MediaInfo(120,1920,1080,true,"yuv420p")){
        Source=original,SourceWidth=1920,SourceHeight=1080},60);
    return output;
}
var twin=Twin();
var external=Twin(false);
var tampered=Twin();
File.WriteAllBytes(tampered,new byte[4096]);
Check(db.SweepDuplicateCache(uid,false,default).Files>=2&&File.Exists(twin),"仅盘点，不移除");
using(var hold=File.Open(twin,FileMode.Open,FileAccess.Read,FileShare.Read))
    Check(db.SweepDuplicateCache(uid,true,default).Files==0,"打开中的副本不能回收，同长度变更禁止回收");
Check(db.SweepDuplicateCache(uid,true,default).Files==1&&!File.Exists(twin)&&File.Exists(live.Output)&&
    File.Exists(external)&&File.Exists(tampered),"保留排片引用、变更和未登记文件，仅核销与留存文件完全相同的冗余副本");
var busy=Twin();
using(var lease=new FileStream(Path.Combine(cache,"41.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose))
    Check(db.SweepDuplicateCache(uid,true,default).Files==0&&File.Exists(busy),"出片占用时不回收");
Check(db.SweepDuplicateCache(uid,true,default).Files==1&&db.SweepDuplicateCache(uid,true,default).Files==0,"再次执行不重复回收");
string Interrupted(bool old=true,bool signature=true){
    string file=Path.Combine(cache,"xuji-cut-"+Guid.NewGuid().ToString("N")+".mp4");
    var sample=new byte[1000];
    if(signature)"ftypisom"u8.CopyTo(sample.AsSpan(4));
    File.WriteAllBytes(file,sample);
    if(old){File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-2));File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-2));}
    return file;
}
string abandoned=Interrupted(),recent=Interrupted(false),other=Interrupted(true,false),inUse=Interrupted();
using(var hold=File.OpenRead(inUse)){
    Check(db.SweepInterruptedCuts(uid,false,default) is {Files:1,Bytes:1000}&&File.Exists(abandoned),"仅预览 24 小时前受管剪辑临时文件");
    Check(db.SweepInterruptedCuts(uid,true,default).Files==1&&!File.Exists(abandoned)&&File.Exists(recent)&&File.Exists(other)&&
        File.Exists(inUse),"保留新文件、非剪辑文件和占用中的临时文件");
}
using(var sql=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
    DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
    sql.Open();
    using var cmd=sql.CreateCommand();
    var legacy=Render(51);
    Confirm(Send(legacy));
    var latest=Review(51);
    foreach(var mixed in new[]{
        latest with{Action=NativeReview.Public,Passed=true,Reason=null!},
        latest with{Action=NativeReview.Second,Reason="退回仅自见 · 审核中"},
        latest with{Action=NativeReview.Public,Passed=true,Reason="开放浏览 · 正在转码中"}
    }){
        cmd.Parameters.Clear();
        cmd.CommandText="UPDATE native_reviews SET record=$body WHERE uid=$uid AND aid=$aid";
        cmd.Parameters.AddWithValue("$body",System.Text.Json.JsonSerializer.Serialize(mixed));
        cmd.Parameters.AddWithValue("$uid",uid);
        cmd.Parameters.AddWithValue("$aid",mixed.Aid);
        if(cmd.ExecuteNonQuery()!=1)throw new Exception("未写入模拟旧回执");
        Check(Sweep(true) is {Files:0,Archived:0}&&File.Exists(legacy.Output),
            "旧库审核说明缺失或状态冲突时不能回收或归档 · "+(mixed.Reason??"缺失"));
    }
    Observe(51,0);
    Check(Sweep(true).Archived==1&&!File.Exists(legacy.Output),"同代次明确通过后仍可归档");
    var spare=Twin();
    cmd.Parameters.Clear();
    cmd.CommandText="CREATE TABLE IF NOT EXISTS native_held_episode_split(uid INTEGER,record TEXT);";
    cmd.ExecuteNonQuery();
    cmd.CommandText="INSERT INTO native_held_episode_split(uid,record) VALUES(1000,$body)";
    cmd.Parameters.AddWithValue("$body",System.Text.Json.JsonSerializer.Serialize(new{Original=inUse,Selected=spare}));
    cmd.ExecuteNonQuery();
    Check(db.SweepInterruptedCuts(uid,true,default).Files==0&&db.SweepDuplicateCache(uid,true,default).Files==0&&
        File.Exists(spare)&&File.Exists(inUse),"跨账号的持久化分 P 选片覆盖缓存清理");
}
sealed class InlineProgress(Action<string> report):IProgress<string>{
    public void Report(string text)=>report(text);
}
sealed class OfflineOnly:HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>
        throw new InvalidOperationException("隔离测试禁止网络请求");
}
