using System.Text.Json;
using Xuji.Core;

if(args.Length!=2||!Path.GetFullPath(args[1]).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("请指定 FFmpeg 和 E 盘隔离测试目录。");
var root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(args[1]),"review-"+Guid.NewGuid().ToString("N"))).FullName;
MediaEngine.RejectLinks(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("资料");
Console.WriteLine(root);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timeout.Token;
string encoder=Path.GetFullPath(args[0]);
int checks=0;
void Check(bool ok,string label){
    if(!ok)throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
    checks++;
}
async Task Clip(string path,int length,bool tail=false){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var video=tail?"color=c=red:size=640x360:rate=24":"testsrc2=size=1920x1080:rate=24";
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",video,
        "-f","lavfi","-i","sine=frequency=510:sample_rate=48000","-t",length.ToString(),
        ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
}
const string show="星港",id="90312";
const long uid=99;
string first=Path.Combine(root,"审核.mp4"),second=Path.Combine(root,"新长审核.mp4"),basic=Path.Combine(root,"快速上传.mp4");
var dirs=new MediaFolders(Folder("原片"),Folder("成片"));
string raw=MediaLibraryPaths.EpisodePath(dirs.Download,show,2);
string output=MediaLibraryPaths.EpisodePath(dirs.Output,show,2);
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(encoder);
db.UpsertLibraryShow(id,show,show,[],"72");
db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
db.BindBangumi(id,100);
foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(id,permission,true);
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),dirs);
await Clip(raw,4);
await Clip(basic,1,true);
await Clip(first,2,true);
await Clip(second,3,true);
var sidecar=JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title=show,output=raw,
    playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}});
File.WriteAllText(raw+".download.json",sidecar);
var receipt=await LocalEpisodeRender.PrepareAsync(raw,output,encoder,basic,null,ct,ct.ThrowIfCancellationRequested);
var initial=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
    [new(72,"全12集【星港】【简中字幕】周三更新",0,2,[1,3],true)],1);
var item=NativeLibraryQueue.Build(db,initial,uid,ct).Snapshot.Queue.Items.Single();
Check(item.Fresh?.Local!=null&&item.Title.Contains("简中字幕")&&item.FreshSha256==receipt.OutputHash,"正式本地排片生成简中正片和短版成片依据");
NativePost Post(string digest,long number,NativeReview? prior=null,long account=uid){
    var pending=new NativePost(account,72,2,item.Title,digest,0,"","传输中",DateTimeOffset.UtcNow);
    var link=prior==null?null:db.ReplacementOrigin(prior,db.Shows().Single(x=>x.Id==id),100);
    db.ClaimPost(pending,prior);
    return db.AdvancePost(pending,"已受理",number,$"BV{number:D10}",prior,link);
}
CreatorDirectory DirectoryFor(NativePost p,string reason="片头需复核",int state=-2)=>initial with{
    Captured=DateTimeOffset.UtcNow,Videos=[..initial.Videos,new(p.Aid,p.Bvid,p.Title,state,reason)]};
NativeReview Observe(NativePost p,CreatorDirectory data){
    db.ObserveReviews(p.Uid,data);
    return db.NativeReviews(p.Uid).Single(r=>r.Aid==p.Aid);
}
var p=Post(receipt.OutputHash,2);
var data=DirectoryFor(p);
var row=Observe(p,data);
Check(row.Action==NativeReview.First&&db.ReviewSource(row)==null&&db.FindReviewMedia(row,ct)?.Source==raw,
    "仅有本地排片凭据、没有旧接收任务时找回本集原片");
var wrong=Post(receipt.SourceHash,200,null,100);
Check(db.FindReviewMedia(Observe(wrong,DirectoryFor(wrong)),ct)==null,"非本账号原投稿成片指纹不接受");
Check(db.FindReviewMedia(row with{Episode=1},ct)==null&&db.FindReviewMedia(row with{Bvid="其他"},ct)==null,
    "回执集号和 BV 均须匹配");
var progress=new RenderProgress();
Task<CutResult?> Render(NativeReview r,CreatorDirectory d,string path,Func<bool>? current=null,CancellationToken? token=null)=>
    NativeReviewMedia.RenderAsync(RuntimePaths.Database,r,d,path,progress,token??ct,current??(()=>true));
var denied=DirectoryFor(p,"版权待确认");
Check(await Render(Observe(p,denied),denied,first)==null,"不自动处理权利待核的稿件");
row=Observe(p,data);
Check(await Render(row,data,second)==null&&await Render(row,data,first,()=>false)==null&&
      await Render(row,data with{Pages=2},first)==null&&await Render(row,data with{Captured=DateTimeOffset.UtcNow.AddHours(-1)},first)==null,
    "片尾错档、账号失效、缺页或过期均停止");
using(var cancelled=new CancellationTokenSource()){
    cancelled.Cancel();
    try{await Render(row,data,first,token:cancelled.Token);throw new Exception("忽略取消");}
    catch(OperationCanceledException){Check(db.NativeReviews(uid).Contains(row),"取消不记修订");}
}
db.SetPermission(id,"upload",false);
Check(db.FindReviewMedia(row,ct)==null,"关闭上传授权后不再自动修订");
db.SetPermission(id,"upload",true);
File.WriteAllText(raw+".download.json",sidecar.Replace("-1-2.html","-1-3.html"));
Check(db.FindReviewMedia(row,ct)==null,"错集字幕证据不认作已验证简中");
File.WriteAllText(raw+".download.json",sidecar);
async Task Corrupt(string file,Func<Task> test){
    var stamp=File.GetLastWriteTimeUtc(file);
    void Flip(){
        using(var stream=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            stream.Position=stream.Length-1;int last=stream.ReadByte();
            stream.Position=stream.Length-1;stream.WriteByte((byte)(last^1));
        }
        File.SetLastWriteTimeUtc(file,stamp);
    }
    Flip();
    try{await test();}finally{Flip();}
}
foreach(string file in new[]{raw,output})await Corrupt(file,async()=>{
    Check(LocalEpisodeRender.Read(raw,output)!=null&&await Render(row,data,first)==null,
        (file==raw?"原片":"原投稿成片")+"同长度、同时间戳改动仍中止");
});
int guards=0;
try{await Render(row,data,first,()=>++guards<2);throw new Exception("未复核账号");}
catch(InvalidOperationException){Check(guards==2&&db.NativeReviews(uid).Contains(row),"校验期间切换账号停止出片");}
var folder=NativeReviewMedia.OutputFolder(uid);
var archive=NativeReviewMedia.ManagedFolder(uid,show);
Check(folder.StartsWith(dirs.Output+"\\")&&folder!=NativeReviewMedia.OutputFolder(100),"非 C 出片目录按账号隔离");
guards=0;
try{await Render(row,data,first,()=>++guards<3);throw new Exception("未在保存前复核账号");}
catch(InvalidOperationException){
    Check(guards==3&&db.NativeReviews(uid).Contains(row)&&!Directory.EnumerateFiles(folder).Any(),
        "编码期间切换账号时清理本次临时文件，不保存或关联修订");
}
try{
    NativeReviewMedia.ValidateOutput(row,raw,first,Path.Combine(dirs.Output,"wrong.mp4"));
    throw new Exception("放宽了普通出片路径");
}catch(InvalidDataException){Check(true,"仅修订受管目录允许与片尾共用上级目录");}
using(var gate=new FileStream(Path.Combine(folder,$"{row.Aid}.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){
    try{await Render(row,data,first);throw new Exception("重复领取");}
    catch(IOException){Check(true,"同一回执并发领取被阻止");}
}
progress.Lines.Clear();
var a=await Render(row,data,first)??throw new Exception("第一档未出片");
Check(progress.Lines.Any(line=>new[]{24,25,26}.Any(cq=>line.Contains($"NVENC · CQ {cq} ")))&&
    progress.Lines.Any(line=>line.Contains('%')&&line.Contains(" / 00:00:06"))&&
    !progress.Lines.Any(line=>line.Contains("100.0%")),"实测自动 CQ 档位、时间进度，封装与验片前不报完成");
var saved=Observe(p,data);
Check(a.Media.Duration is >5.8 and <6.2&&a.Media.Width==1920&&a.Media.Height==1080&&a.Source==raw&&
      a.Sha256==MediaEngine.Hash(a.Output)&&Path.GetDirectoryName(a.Output)==archive&&
      saved.Input?.Digest==receipt.SourceHash&&saved.Digest==a.Sha256,
    $"第一档 NVENC 原片 4 秒加片尾 2 秒，成片 {a.Media.Duration:F3} 秒，原片与修订指纹落库");
Check(await db.CoverProgrammeAsync(encoder,a.Output,a.Sha256,ct) is >3.95 and <4.05,"修订封面边界保留本集正片时长");
Check(await Render(row,data,first)==null&&await Render(saved,data,first)==null&&Directory.GetFiles(archive,"*.mp4").Length==1&&
    Directory.GetFiles(folder,"*.mp4").Length==0&&db.IsManagedRevisionFile(saved,a.Output),
    "同一回执已完成后不重复出片");
var permit=NativeAutoSlot.Arm(db,uid,null,false,DateTimeOffset.UtcNow);
var managed=db.ManagedRevision(uid,permit,data)??throw new Exception("未识别受管修订");
Check(managed.Revision==saved&&managed.File==a.Output,"已完成修订可由受管队列按当前账号和本集识别");
await db.RequirePublishQualityAsync(managed,ct);
await Corrupt(raw,async()=>{
    try{await db.RequirePublishQualityAsync(managed,ct);throw new Exception("投稿前漏查原片");}
    catch(InvalidDataException ex){Check(ex.Message.Contains("原片内容"),"修订完成到提交前原片内容变化仍会拒绝");}
});
var p2=Post(saved.Digest,4,saved);
var next=DirectoryFor(p2);
var revised=Observe(p2,next);
Check(revised.Action==NativeReview.Second&&db.FindReviewMedia(revised,ct)?.Source==raw,"首次修订退回后追溯同集历史短版回执");
var b=await Render(revised,next,second)??throw new Exception("第二档未出片");
Check(b.Source==raw&&b.Media.Duration is >6.8 and <7.2&&b.Sha256!=a.Sha256&&MediaEngine.Hash(a.Output)==saved.Digest,
    $"第二档 NVENC 原片重新拼接，成片 {b.Media.Duration:F3} 秒，未叠加第一档片尾");
var p3=Post(b.Sha256,5,Observe(p2,next));
var lastData=DirectoryFor(p3,"退回仅自见 · 稿件中发现问题。");
var last=Observe(p3,lastData);
Check(last.Action==NativeReview.Stop&&!last.CanSubmitRevision&&!last.CanEdit&&last.Attempt==2&&
    db.ReviewCandidates(uid,new HashSet<(long,int)>{(72,2)}).Length==0,"初稿和两档均退回直接停投，无第四次投稿或第三档出片");
var refused=lastData;
var stopItem=db.PostingHolds(uid).Single();
Check(!stopItem.NeedsNewSource&&stopItem.SeriesEnabled&&stopItem.Aid==p3.Aid&&stopItem.Episode==2&&
      db.ManagedRevision(uid,permit,refused)==null,"第三次退回只暂停本集，停投列表显示当前稿，不再领取");
Check((await db.CheckPostingHoldAsync(uid,stopItem,refused,ct)).Contains("可沿用")&&
    db.PostingHolds(uid).Single()==stopItem,"普通停投可核对原片，单纯检测不恢复");
async Task Refuse(Func<Task> action,string name){
    try{await action();throw new Exception("未拦截 "+name);}
    catch(InvalidDataException){Check(true,name);}
}
await Refuse(()=>db.ResumePostingHoldAsync(100,stopItem,refused,ct),"不能跨账号恢复");
await Refuse(()=>db.ResumePostingHoldAsync(uid,stopItem,refused with{Captured=DateTimeOffset.UtcNow.AddHours(-2)},ct),
    "过期目录不能恢复");
await Refuse(()=>db.ResumePostingHoldAsync(uid,stopItem,DirectoryFor(p3,"开放浏览",0),ct),"恢复前若已公开则拒绝操作");
await Refuse(()=>db.ResumePostingHoldAsync(uid,stopItem,refused with{Videos=[..refused.Videos,new(97,"BV0000000097",p3.Title,0,"")]},ct),
    "同集存在另一条公开稿则不能恢复");
Check((await db.ResumePostingHoldAsync(uid,stopItem,refused,ct)).Contains("已恢复")&&db.PostingHolds(uid).Length==0&&
    db.NativePosts(uid).Single()==p3,"普通停投恢复仍保留原回执，不立即发稿");
await Refuse(()=>db.ResumePostingHoldAsync(uid,stopItem,refused,ct),"旧列表不能重复恢复同一集");
var resumed=Observe(p3,refused);
Check(resumed.Action==NativeReview.ReplacedAction&&resumed.Attempt==-1&&resumed.Tail=="快速上传.mp4"&&
    resumed.Input?.Digest==receipt.SourceHash&&resumed.RestartAid==p3.Aid&&db.FindReviewMedia(resumed,ct)?.Source==raw,
    "原片未换时用户可显式恢复，先准备快速版");
var published=DirectoryFor(p3,"开放浏览",0);
Check(Observe(p3,published).Passed,"第二档稿件公开后通过记录生效");
var returned=Observe(p3,DirectoryFor(p3));
Check(returned.Action==NativeReview.Repair&&db.FindReviewMedia(returned,ct)?.Source==raw,
    "两次修订后曾公开再退回仍能沿回执追溯最初正片");
var limitedPost=Post(receipt.OutputHash,201,null,101);
var limitedData=DirectoryFor(limitedPost,"稿件流量受到影响",0) with{
    Seasons=[initial.Seasons[0] with{Count=3,Members=[1,201,3]}]};
var limited=Observe(limitedPost,limitedData);
var draft=await Render(limited,limitedData,first);
Check(limited.Restricted&&draft?.Source==raw&&Observe(limitedPost,limitedData).Input?.Digest==receipt.SourceHash&&
    db.NativePosts(101).Single()==limitedPost,"公开稿仅在本地准备草稿，保留原稿及摘要");
string mkv=Path.Combine(Folder("手选原片"),"样本.mkv");
await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-i",raw,"-c","copy",mkv],ct);
var manual=Path.Combine(MediaLibraryPaths.PrepareFolder(Path.Combine(folder,"手动")),"manual.mp4");
var m=await VideoCoverFrames.RenderRevisionAsync(new(mkv,first,manual,0,null,20){Revision=row},encoder,ct);
Check(m.Source==mkv&&m.Media.Duration is >5.8 and <6.2&&Path.GetDirectoryName(m.Output)!=folder,"MKV 正片可拼接，手选目录与自动目录隔离");

// This is an offline, labelled rejection of a synthetic colour chart.
const long alt=103;
var blocked=Post(receipt.OutputHash,302,null,alt);
var blockedData=DirectoryFor(blocked,"退回仅自见 · 涉嫌色情");
var held=Observe(blocked,blockedData);
var special=db.PostingHolds(alt).Single();
Check(held.Action==NativeReview.SexualHold&&special.NeedsNewSource&&
    db.ReviewCandidates(alt,new HashSet<(long,int)>{(72,2)}).Length==0,"涉及色情只列为待换片，不能进入加长或上传");
await Refuse(()=>db.CheckPostingHoldAsync(alt,special,blockedData,ct),"未替换原始文件不得通过核对");
await Refuse(()=>db.ResumePostingHoldAsync(alt,special,blockedData,ct),"原片未变不能恢复涉色情停投");
var previousRaw=Path.Combine(root,"fixture-original.mp4");
File.Move(raw,previousRaw);
try{
    await Clip(raw,5);
    var newHash=MediaEngine.Hash(raw);
    Check(newHash!=receipt.SourceHash&&(await db.CheckPostingHoldAsync(alt,special,blockedData,ct)).Contains("已识别新原片")&&
        db.PostingHolds(alt).Single()==special,"原路径替换为不同 1080p 原片后可核对，仍须用户手动恢复");
    await db.ResumePostingHoldAsync(alt,special,blockedData,ct);
    var reset=Observe(blocked,blockedData);
    Check(reset.Action==NativeReview.ReplacedAction&&reset.Input?.Digest==newHash&&reset.Input.File==raw&&
        db.NativePosts(alt).Single()==blocked&&db.PostingHolds(alt).Length==0,"锁定新原片指纹，未触发外发");
    var shortCut=await Render(reset,blockedData,basic)??throw new Exception("恢复后未能从新原片出片");
    var redone=Observe(blocked,blockedData);
    var altPermit=NativeAutoSlot.Arm(db,alt,null,false,DateTimeOffset.UtcNow);
    var ready=db.ManagedRevision(alt,altPermit,blockedData)??throw new Exception("换片后没有进入受管排片");
    await db.RequirePublishQualityAsync(ready,ct);
    Check(shortCut.Media.Duration is >5.8 and <6.2&&ready.File==shortCut.Output&&redone.Digest==shortCut.Sha256&&
        redone.Input?.Digest==newHash&&MediaEngine.Hash(output)==receipt.OutputHash,"换片重新走正常快速版出片和排片，保留原成片");
    var restarted=Post(redone.Digest,303,redone,alt);
    var again=DirectoryFor(restarted,"新增退回原因") with{Videos=[..blockedData.Videos,
        new(restarted.Aid,restarted.Bvid,restarted.Title,-2,"新增退回原因")]};
    var after=Observe(restarted,again);
    Check(after.Attempt==0&&after.RestartAid==blocked.Aid&&after.Action==NativeReview.First&&
        db.FindReviewMedia(after,ct)?.SourceDigest==newHash,"换片后的新稿若退回，重新从第一次加长起算并使用新原片");
}finally{
    File.Move(previousRaw,raw,true);
}

// A pre-library job has its own frozen arrival, source and completion records.
RuntimePaths.TestDirectory=Folder("旧接收资料");
using(var legacy=new Store(RuntimePaths.Database)){
    string ending=Path.Combine(Folder("接收输入"),"旧短版.mp4");
    await Clip(ending,1,true);
    var now=DateTimeOffset.UtcNow.AddSeconds(-4);
    var detail=new SiteDetail(id,show,1,"日本",2,"ok",[2],[],[],[],[]);
    legacy.RecordScan(new SiteScan("offline","main",now,[1,2,3,4,5,6,7],[detail]),now);
    legacy.ConfirmDiscovery("offline",id,1,now);
    legacy.UpsertLibraryShow(id,show,show,[],"72");
    foreach(var permission in new[]{"tracking","download","upload"})legacy.SetPermission(id,permission,true);
    legacy.ConfigureEncoder(encoder);
    legacy.SetRenderPreferences(new(false,24){Route=RenderRoute.Nvenc});
    legacy.StartDrill();
    legacy.AddIntake(legacy.DiscoveryQueue(now).Single(),raw,ending,false);
    Check(await legacy.ProcessIntake(ct)&&await RenderQueueRunner.RunOne(RuntimePaths.Database,ct)&&
        legacy.RenderJobs().Single().State=="completed","旧版接收任务实际完成正片接收和 GPU 出片");
    legacy.Stop();
    var job=legacy.Intakes().Single();
    var pending=new NativePost(uid,72,2,item.Title,MediaEngine.Hash(job.Output),0,"","传输中",DateTimeOffset.UtcNow);
    legacy.ClaimPost(pending);
    var accepted=legacy.AdvancePost(pending,"已受理",2,"BV0000000002");
    var directory=DirectoryFor(accepted);
    legacy.ObserveReviews(uid,directory);
    var rejected=legacy.NativeReviews(uid).Single();
    Check(legacy.ReviewSource(rejected)==job&&legacy.FindReviewMedia(rejected,ct)?.Intake==job,
        "既有接收回执仍按原任务、同剧同季及本集绑定");
    await Corrupt(job.Output,async()=>Check(await Render(rejected,directory,first)==null,
        "旧接收的历史成片被改动时不自动出片"));
    var cut=await Render(rejected,directory,first);
    Check(cut?.Source==job.Local&&cut.Media.Duration is >5.8 and <6.2&&
        legacy.NativeReviews(uid).Single().Input?.Digest==job.Digest,
        "旧接收直接使用已验证原片，修订成片及来源摘要可恢复");
}
Console.WriteLine("通过 "+checks+" 项本地修订检查");
sealed class RenderProgress:IProgress<string>{
    internal List<string> Lines {get;}=new();
    public void Report(string text)=>Lines.Add(text);
}
