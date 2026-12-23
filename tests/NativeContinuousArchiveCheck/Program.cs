using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请设置 E 盘隔离临时目录。");
void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
static Task<string> Page(DirectoryVideo[] actual,int page,int? total=null)=>Task.FromResult(JsonSerializer.Serialize(new{
    code=0,total=total??actual.Length,rows=actual.Skip(50*(page-1)).Take(50)
        .Select(v=>new{aid=v.Aid,bvid=v.Bvid,title=v.Title,state=v.State,reason=v.Reason})}));
if(args is ["--replay",var left,var right,var protectedId]){
    static CreatorDirectory Load(string file){
        using var doc=JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    }
    var before=Load(left);
    var after=Load(right);
    long target=long.Parse(protectedId);
    Check(before.Captured<after.Captured&&before.Videos.Single(v=>v.Aid==target)==after.Videos.Single(v=>v.Aid==target),
        "按时间顺序回放，关联稿件身份和状态未变化");
    int called=0;
    var delta=await NativeCreator.RecheckArchiveHead(before with{Captured=DateTimeOffset.UtcNow},
        n=>{called++;return Page(after.Videos,n);},()=>{},[],new HashSet<long>{target});
    Check(delta.Length==0&&called==1,$"真实目录 {before.Videos.Length} → {after.Videos.Length}，只读 {called} 页，关联稿件未受影响");
    return;
}
var original=Enumerable.Range(1,476).Select(i=>new DirectoryVideo(i,$"BV{i:D10}",$"其他作品 第{i}话",0,"开放浏览")).ToArray();
var baseline=new CreatorDirectory(DateTimeOffset.UtcNow,original,[new(72,"星港",0,0,[],true)],10);
var reads=0;
var guards=0;
Task<DirectoryVideo[]> Head(DirectoryVideo[] data,NativePost[]? receipts=null,CreatorDirectory? old=null,
    long[]? pinned=null,Func<int,int>? totals=null)=>NativeCreator.RecheckArchiveHead(old??baseline,page=>{
        reads++;
        return Page(data,page,totals?.Invoke(page));
    },()=>guards++,receipts??[],(pinned??[]).ToHashSet());
async Task Refuse(Func<Task> run,string label){
    try{await run();throw new Exception("未阻止 "+label);}
    catch(ArchiveRefreshRequiredException){Check(true,label+"，要求重新核对目录");}
}
await Head(original);
Check(reads==1,$"自动流程无新增时只读首屏，实际读取 {reads} 页");
Check(guards==2,"首屏读取前后均校验授权");
reads=0;
await NativeCreator.RecheckArchives(baseline,page=>{reads++;return Page(original,page);},()=>{});
Check(reads==10,"手动投稿保持全量逐页核对");
NativePost Receipt(int ep)=>new(99,72,ep,$"第{ep}话【星港】",ep.ToString("X64"),8000+ep,
    $"BV{8000+ep:D10}","已受理",DateTimeOffset.UtcNow);
static DirectoryVideo Pending(NativePost p)=>new(p.Aid,p.Bvid,p.Title,-1,"审核中");
var known=Receipt(1);
var shown=Pending(known);
reads=0;
Check((await Head([shown,..original],[known])).SequenceEqual([shown])&&reads==1,"本轮受理的新稿可在首屏确认");
Check((await Head(original,[known])).Length==0,"已受理但暂未在目录出现，不当作新稿或删除");
var additions=Enumerable.Range(1,53).Select(Receipt).ToArray();
DirectoryVideo[] expanded=[..additions.Select(Pending),..original];
reads=0;
Check((await Head(expanded,additions)).Length==53&&reads==2,"53 份确定新增仅多读必要增量页");
await Refuse(()=>Head(expanded,additions,totals:n=>n==1?expanded.Length:expanded.Length-1),"翻页总数变化");
await Refuse(()=>Head([shown,..original]),"非本轮新增稿");
await Refuse(()=>Head(original[1..]),"总数减少");
await Refuse(()=>Head([shown,..original[1..]],[known]),"新增掩盖原稿消失");
await Refuse(()=>Head([shown with{Title="已改名"},..original],[known]),"受理后标题发生变化");
await Refuse(()=>Head([shown with{Bvid=original[0].Bvid},..original],[known]),"新增稿错误 BV 号");
await Refuse(()=>Head([original[0],..original[..^1]]),"重复稿件");
await Refuse(()=>Head([original[0] with{Title="新标题"},..original[1..]]),"原稿标题变化");
await Refuse(()=>Head([..original[..49]],totals:_=>original.Length),"首屏缺行");
var processing=original[0] with{State=-1,Reason="审核中"};
var earlier=baseline with{Videos=[processing,..original[1..]]};
var queued=earlier with{Videos=[processing with{State=-30},..original[1..]]};
reads=0;
Check((await Head(earlier.Videos,old:queued)).Length==0&&reads==1,"无关稿件审核中 -30 转 -1 只读首屏");
await Refuse(()=>Head(queued.Videos,old:earlier),"无关稿件审核中 -1 倒退为 -30");
await Head(original,old:earlier);
await Head([original[0] with{State=-2,Reason="退回仅自见 · 稿件中发现问题。"},..original[1..]],old:earlier);
Check(true,"无关稿件从审核中进入正常公开或普通退回可继续");
var returned=processing with{State=-2,Reason="退回仅自见 · 稿件中发现问题。"};
var detailOnly=earlier with{Videos=[returned with{Reason="退回仅自见"},..original[1..]]};
await Head([returned,..original[1..]],old:detailOnly);
Check(true,"无关稿件同为普通退回，单稿和列表文案有差别");
await Refuse(()=>Head([returned,..original[1..]],old:detailOnly,pinned:[returned.Aid]),"原稿退回说明变化");
await Refuse(()=>Head([returned with{Reason="退回仅自见 · 账号禁止投稿"},..original[1..]],old:detailOnly),"退回说明变为账号限制");
await Refuse(()=>Head(original,old:detailOnly),"退回和公开不可视为同一状态");
await Refuse(()=>Head(original,old:earlier,pinned:[processing.Aid]),"关联旧稿状态变化");
await Refuse(()=>Head([processing,..original[1..]]),"已公开稿件倒退为审核中");
await Refuse(()=>Head([original[0] with{Reason="稿件流量受影响"},..original[1..]],old:earlier),"审核后出现流量限制");
await Refuse(()=>Head([original[0] with{State=-2,Reason="退回仅自见 · 账号禁止投稿"},..original[1..]],old:earlier),"敏感退回");
await Refuse(()=>Head([shown with{State=-4,Reason="已锁定"},..original],[known]),"受理稿已锁定");

var root=Directory.CreateTempSubdirectory("Xuji-Archive-").FullName;
RuntimePaths.TestDirectory=root;
var path=RuntimePaths.Database;
try{
    using var db=new Store(path);
    db.UpsertLibraryShow("90312","星港","星港",[],"72");
    db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
    db.BindBangumi("90312",100);
    foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("90312",key,true);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    NativeAutoSlot Arm()=>NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
    var grant=Arm();
    var category=new NativeCategory(27,"动画","综合动画",127);
    (CreatorQueueItem,NativePost) Take(NativeAutoSlot permit,int ep,string? title=null){
        var receipt=Receipt(ep);
        var post=receipt with{Stage="传输中",Aid=0,Bvid="",Title=title??receipt.Title};
        var item=new CreatorQueueItem(ep,"72","星港",ep,post.Title,$"{ep}.mp4","done","pending",false,false,false,false,null,true);
        item=item with{Fresh=new(path,"90312",100,1,0,0,post.Sha256,item,"简中")};
        permit.Take(db,99,item,category,DateTimeOffset.UtcNow);
        db.ClaimPost(post);
        return (item,post);
    }
    var (_,first)=Take(grant,1);
    var accepted=db.AdvancePost(first,"已受理",known.Aid,known.Bvid);
    grant.Complete(db,accepted);
    var (item,pending)=Take(grant,12);
    var snapshot=grant.AcceptedThisRun;
    snapshot[0]=snapshot[0] with{Title="被替换"};
    Check(grant.AcceptedThisRun.Single()==accepted&&grant.AcceptedHere(accepted)&&!grant.AcceptedHere(snapshot[0]),
        "本轮受理快照不可从外部修改");
    Task Verify(NativePost[] list,NativeAutoSlot? other=null)=>NativeCreator.RecheckContinuousArchives(
        baseline,n=>Page([shown,..original],n),_=>throw new Exception("首投无需查询历史原稿"),()=>{},
        db,pending,item with{ContinuousReview=(other??grant,list)});
    await Verify(grant.AcceptedThisRun);
    Check(true,"已领取目标与同一授权回执均经本机台账核实");
    var fourth=new DirectoryVideo(8104,"BV0000008104","第4话『脑洞学生会！』【简中字幕】",-1,"审核中");
    var full=baseline with{Videos=[fourth,shown,..original]};
    foreach(int index in new[]{0,1}){
        var later=full.Videos.ToArray();
        later[index]=later[index] with{State=-2,Reason="退回仅自见 · 稿件中发现问题。"};
        reads=0;
        await NativeCreator.RecheckContinuousArchives(full,n=>{reads++;return Page(later,n);},
            _=>throw new Exception("无关集不应读取单稿"),()=>{},db,pending,
            item with{ContinuousReview=(grant,grant.AcceptedThisRun)});
        Check(reads==1,index==0?"478 条中仅第 4 话由审核中转普通退回，继续上传":
            "同一合集第 1 话本轮受理后普通退回，不阻塞第 12 话");
    }
    await Refuse(()=>Verify([accepted with{Uid=88}]),"其他账号同名回执");
    await Refuse(()=>Verify([accepted with{Sha256=new string('A',64)}]),"本轮回执摘要被替换");
    await Refuse(()=>Verify([accepted],Arm()),"其他授权提供的回执");
    using var scratch=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
    scratch.Open();
    using var change=scratch.CreateCommand();
    change.CommandText="UPDATE native_posts SET title='另一份' WHERE aid=8001";
    change.ExecuteNonQuery();
    await Refuse(()=>Verify([accepted]),"本机受理台账已变化");
    change.CommandText="UPDATE native_posts SET title='第1话【星港】' WHERE aid=8001";
    change.ExecuteNonQuery();
    grant.Cancel();
    await Refuse(()=>Verify([accepted]),"本次授权已取消");
    var suspectGrant=Arm();
    var (_,suspect)=Take(suspectGrant,33,"第 34 集【星港】【繁中字幕】");
    var suspectAccepted=db.AdvancePost(suspect,"已受理",8033,"BV0000008033");
    suspectGrant.Complete(db,suspectAccepted);
    var (next,nextPost)=Take(suspectGrant,34);
    await Refuse(()=>NativeCreator.RecheckContinuousArchives(baseline,n=>Page([Pending(suspectAccepted),..original],n),
        _=>throw new Exception(),()=>{},db,nextPost,next with{ContinuousReview=(suspectGrant,suspectGrant.AcceptedThisRun)}),
        "即使是本次受理回执，标题有当前同集线索也停止写入");
    suspectGrant.Cancel();

    var oldVideo=shown with{State=-2,Reason="退回仅自见 · 稿件中发现问题。"};
    var deep=baseline with{Videos=[..original[..401],oldVideo,..original[402..]],Captured=DateTimeOffset.UtcNow};
    db.ObserveReviews(99,deep);
    var revision=db.NativeReviews(99).Single(r=>r.Aid==accepted.Aid);
    db.SaveRevision(revision,new CutResult("longer.mp4",new string('E',64),null!));
    revision=db.NativeReviews(99).Single(r=>r.Aid==accepted.Aid);
    var retry=new CreatorQueueItem(0,"72","星港",1,revision.Title,revision.Output,
        "done","pending",false,false,false,false,null,true){Revision=revision};
    var retryGrant=Arm();
    retryGrant.Take(db,99,retry,category,DateTimeOffset.UtcNow);
    var claim=first with{Sha256=revision.Digest,Updated=DateTimeOffset.UtcNow};
    db.ClaimPost(claim,revision);
    int details=0;
    var check=new NativeArchiveReadback(99,oldVideo.Aid,oldVideo.Bvid,oldVideo.Title,-2,
        "退回仅自见","稿件中发现问题。",1,300,4,27,1,null,true);
    Task Revision(Func<NativePost,Task<NativeArchiveReadback>> fetch)=>NativeCreator.RecheckContinuousArchives(
        deep,n=>{reads++;return Page(deep.Videos,n);},fetch,()=>{},db,claim,
        retry with{ContinuousReview=(retryGrant,retryGrant.AcceptedThisRun)});
    reads=0;
    await Revision(post=>{
        if(post!=accepted)throw new Exception("未按原始回执读取");
        details++;return Task.FromResult(check);
    });
    Check(reads==1&&details==1,"第 402 条原稿只查首屏和原始 BV，无需扫描第 2 至 10 页");
    await Refuse(()=>Revision(_=>Task.FromResult(check with{State=0,Pending=false})),"原稿已经公开");
    await Refuse(()=>Revision(_=>Task.FromResult(check with{Explanation="有新反馈"})),"原稿反馈改变");
    await Refuse(()=>Revision(_=>Task.FromResult(check with{Bvid="BV0000000099"})),"原稿 BV 不符");
    await Refuse(()=>Revision(_=>throw new InvalidDataException("单稿身份不符")),"单稿详情解析不符");
    var interrupted=new PreSubmitInterruption(99,72,100,1,claim.Sha256,null,new ArchiveRefreshRequiredException());
    Check(interrupted.RequiresDirectoryRefresh&&
        !new PreSubmitInterruption(99,72,100,1,claim.Sha256,null,new IOException()).RequiresDirectoryRefresh,
        "区分目录冲突与普通连接中断");
}finally{
    SqliteConnection.ClearAllPools();
    foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
    if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
}
