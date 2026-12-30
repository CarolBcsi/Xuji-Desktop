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
var aged=baseline with{Captured=baseline.Captured.AddMinutes(-48)};
var fewer=baseline with{Videos=original[1..]};
Check(NativeCreator.SameUploadScope(aged,fewer,72)&&aged.Captured<baseline.Captured.AddMinutes(-40),
    "只读完整目录允许无关稿件消失，未延长原工作台目录有效期");
Check(!NativeCreator.SameUploadScope(aged,fewer with{Videos=[original[0] with{Title="不同稿件"},..original[2..]]},72)&&
    !NativeCreator.SameUploadScope(aged,fewer with{Videos=[original[0] with{Aid=9000},..original[2..]]},72)&&
    !NativeCreator.SameUploadScope(aged,fewer with{Seasons=[new(72,"星港",0,1,[2],true)]},72)&&
    !NativeCreator.SameUploadScope(aged,fewer with{Pages=1},72)&&
    !NativeCreator.SameUploadScope(aged,fewer with{Captured=aged.Captured},72),
    "长传复核拒绝标题或身份替换、目标合集变化、缺页和过期快照");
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
async Task TestMemberReadback(){
    var parse=typeof(NativeCreator).GetMethod("Data",System.Reflection.BindingFlags.Static|
        System.Reflection.BindingFlags.NonPublic)!.CreateDelegate<Func<JsonElement,string,JsonElement>>();
    const string season="/x2/creative/web/season";
    int calls=0,pauses=0;
    var expected=new NativeMembers(72,"星港",0,[],123);
    Task<NativeMembers> Query(string endpoint,int code,bool failAgain=false){
        calls++;
        if(calls==1||failAgain)parse(JsonSerializer.SerializeToElement(new{code,message="example"}),endpoint);
        return Task.FromResult(expected);
    }
    Task WaitAndCheck(){pauses++;return Task.CompletedTask;}
    foreach(string route in new[]{season,season+"/section"}){
        calls=pauses=0;
        var actual=await NativeCreator.ReadUploadMembers(()=>Query(route,21107),WaitAndCheck);
        Check(calls==2&&pauses==1&&actual==expected,"仅重读暂不可用的目标合集，重新核实一次 "+route);
    }
    calls=pauses=0;
    await Refuse(()=>NativeCreator.ReadUploadMembers(()=>Query(season,21107,true),WaitAndCheck),"再次遇到同一合集错误");
    Check(calls==2&&pauses==1,"再次失败退出，无循环读取");
    foreach(var (route,code) in new[]{("/x/web/archives",21107),("/x/vu/web/add/v3",21107),(season,-403)}){
        calls=pauses=0;
        await Refuse(()=>NativeCreator.ReadUploadMembers(()=>Query(route,code),WaitAndCheck),"权限或无关接口");
        Check(calls==1&&pauses==0,"禁止以 21107 为由重试其他接口或权限拒绝");
    }
    calls=pauses=0;
    try{
        await NativeCreator.ReadUploadMembers(()=>Query(season,21107),()=>throw new OperationCanceledException());
        throw new Exception("取消后不应读取");
    }catch(OperationCanceledException){Check(calls==1,"等待时取消立即退出，不再发起读取");}
    calls=pauses=0;
    await Refuse(()=>NativeCreator.ReadUploadMembers(()=>Query(season,21107),
        ()=>throw new ArchiveRefreshRequiredException()),"等待时账号、授权或稿件变化");
    Check(calls==1,"复核失败立即退出");
}
await TestMemberReadback();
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
await Refuse(()=>Head([queued.Videos[0] with{State=-60,Reason="转码中"},..original[1..]],old:queued),"无回执审核中转码中必须复核");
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
{
    var precise=returned with{Reason="已退回 · 第 10 P 涉及身体部位裸露（如露点）"};
    Task<DirectoryVideo[]> CheckHold(DirectoryVideo next,bool matched,bool pinned=false)=>
        NativeCreator.RecheckArchiveHead(earlier with{Videos=[precise,..original[1..]]},
            p=>Page([next,..original[1..]],p),()=>{},[],pinned?new HashSet<long>{precise.Aid}:new HashSet<long>(),
            stoppedDetail:prior=>matched&&prior==precise);
    Check((await CheckHold(returned,true)).Length==0,"其他已停集的具体原因与目录通用标签不冲掉本集传输");
    await Refuse(()=>CheckHold(returned,false),"无独立单集停投证据");
    await Refuse(()=>CheckHold(returned,true,true),"受保护原稿必须完整核查");
    await Refuse(()=>CheckHold(returned with{Reason="退回仅自见 · 账号禁止投稿"},true),"新限制不能被既有单集停投掩盖");
    await Refuse(()=>CheckHold(returned with{Bvid="BV1NN1111111"},true),"停投稿身份变化");
}
await Refuse(()=>Head(original,old:earlier,pinned:[processing.Aid]),"关联旧稿状态变化");
await Refuse(()=>Head([processing,..original[1..]]),"已公开稿件倒退为审核中");
// Observed during an ordinary upload: a different edited original in the
// first 50 changed from traffic restriction to -6. No increase in AID count.
{
    var limited=original[0] with{Reason="稿件流量受影响 · 稿件中发现问题。"};
    var revised=limited with{State=-6,Reason="修改内容待审核… · 稿件中发现问题。"};
    Task<DirectoryVideo[]> Recheck(DirectoryVideo before,DirectoryVideo now,bool hasCid=true,bool pinned=false)=>
        NativeCreator.RecheckArchiveHead(baseline with{Videos=[before,..original[1..]]},
            page=>Page([now,..original[1..]],page),()=>{},[],pinned?new HashSet<long>{limited.Aid}:new HashSet<long>(),
            _=>true,v=>hasCid&&v.Aid==limited.Aid);
    Check((await Recheck(limited,revised)).Length==0,"另一已回读新 CID 的限流原稿修改待审，不阻塞普通投稿");
    Check((await Recheck(revised,original[0])).Length==0,"同一异集正常开放不再中断下一稿");
    await Refuse(()=>Recheck(limited,revised,false),"只有普通受理回执没有编辑 CID");
    await Refuse(()=>Recheck(limited,revised,pinned:true),"本集原稿变化不放宽");
    await Refuse(()=>Recheck(limited,revised with{Bvid="BV9999999999"}),"修改审核对应 BV 变化");
    await Refuse(()=>Recheck(limited,revised with{Title="别的原稿"}),"修改审核标题冲突");
    await Refuse(()=>Recheck(limited,revised with{Reason="修改内容待审核… · 需要验证"}),"修改待审核附验证要求");
    await Refuse(()=>Recheck(limited,revised with{State=-4,Reason="已锁定"}),"修改期间锁定不可忽略");
    await Refuse(()=>Recheck(limited with{Reason=limited.Reason+" · 版权投诉"},revised),"原状态另有权利限制");
    await Refuse(()=>Recheck(revised,original[0] with{Reason="开放浏览 · 账号受限"}),"复审后新状态另有账号限制");
}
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
    db.SetScopePaused("upload","",true);
    var permission=typeof(NativeCreator).GetMethod("Permission",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
    bool Allowed(NativePost? row){
        try{return permission.Invoke(null,[db,"72",1,null,grant,row])!=null;}
        catch(System.Reflection.TargetInvocationException error)when(error.InnerException is InvalidDataException){return false;}
    }
    Check(Allowed(accepted)&&!Allowed(null)&&!Allowed(accepted with{Title="已改名"})&&!grant.SameScope(db,99,DateTimeOffset.UtcNow),
        "暂停新上传只保留原授权和精确回执的入集资格，不允许新投稿或变更身份");
    db.SetScopePaused("upload","",false);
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
    await PendingLabelChecks.Run(db,pending,item with{ContinuousReview=(grant,grant.AcceptedThisRun)},shown,Check);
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
    var transcoding=shown with{State=-60,Reason="转码中"};
    var affected=shown with{State=0,Reason="稿件流量受影响 · 稿件中发现问题。"};
    var reviewing=shown with{State=-1,Reason="审核中 · 稿件中发现问题。"};
    Check(NativeReceiptView.From(accepted,baseline with{Videos=[reviewing,..original]}).Online=="审核中",
        "账号目录 -1 状态展示为审核中，不显示状态待核");
    Task OtherTraffic(DirectoryVideo old,DirectoryVideo next)=>NativeCreator.RecheckContinuousArchives(
        baseline with{Videos=[old,..original]},n=>Page([next,..original],n),
        _=>throw new Exception("异集无需读取原稿"),()=>{},db,pending,item with{ContinuousReview=(grant,grant.AcceptedThisRun)});
    await NativeCreator.RecheckContinuousArchives(baseline,n=>Page([affected,..original],n),
        _=>throw new Exception("异集无需读取原稿"),()=>{},db,pending,item with{ContinuousReview=(grant,grant.AcceptedThisRun)});
    Check(true,"首屏新增本轮已受理的限流稿，仍按实际回执逐集核对");
    await OtherTraffic(transcoding,affected);
    await OtherTraffic(reviewing with{State=-30,Reason="审核中"},transcoding);
    Check(true,"另集已受理且身份不变，审核中 -30 转转码中 -60 不打断当前传输");
    await Refuse(()=>OtherTraffic(reviewing with{State=-30,Reason="审核中"},transcoding with{Reason="转码中 · 权利人投诉"}),"转码伴随投诉仍需复核");
    Check(true,"真实回归：同合集已受理的另一集从转码转公开限流，本次提交仍可进行");
    await OtherTraffic(reviewing,shown with{State=0,Reason="开放浏览"});
    Check(true,"定点回读的审核中含空说明，其他集已正常开放时不打断上传");
    foreach(var text in new[]{"等待审核","待审","稿件审核中","审核中，请耐心等待","视频正在审核中 · 稿件中发现问题。"}){
        await OtherTraffic(reviewing with{State=-30,Reason=text},reviewing with{Reason="审核中"});
        await OtherTraffic(reviewing with{Reason=text},reviewing with{Reason="审核中"});
        await OtherTraffic(reviewing with{Reason=text},shown with{State=0,Reason="开放浏览"});
        Check(true,$"异集「{text}」与列表在审或开放相容");
    }
    await Refuse(()=>OtherTraffic(reviewing with{Reason="等待审核 · 投稿受限"},shown with{State=0,Reason="开放浏览"}),"等待审核混有账号限制");
    await Refuse(()=>OtherTraffic(reviewing with{Reason="视频审核中，需验证"},shown with{State=0,Reason="开放浏览"}),"未知在审说明不能通过");
    await Refuse(()=>OtherTraffic(reviewing with{Reason="审核中 · 账号受限"},shown with{State=0,Reason="开放浏览"}),"审核中的账号限制不能忽略");
    await Refuse(()=>OtherTraffic(fourth,fourth with{State=0,Reason=affected.Reason}),"无本地回执的其他限流稿");
    await Refuse(()=>OtherTraffic(transcoding,affected with{Reason=affected.Reason+" · 投稿受限"}),"流量提示中混入账号限制");
    await Refuse(()=>OtherTraffic(transcoding,affected with{Bvid=fourth.Bvid}),"同 AID 回读错误 BV");
    await Refuse(()=>OtherTraffic(transcoding with{State=-2,Reason="退回"},affected),"旧稿退回转公开限流");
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
