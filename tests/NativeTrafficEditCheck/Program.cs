using Xuji.Core;
using System.Text.Json;

const long uid=99;
const string title="第2话【光影实验室】【简中字幕】",show="光影实验室",signal="稿件流量受影响 · 稿件中发现问题。";
var time=DateTimeOffset.Parse("2026-12-20T07:15:00+00:00");
var original=new DirectoryVideo(33,"BV0000000033",title,0,signal);
var detail=new NativeArchiveReadback(uid,33,original.Bvid,title,0,"开放浏览","",1,2000,1199,27,1,null,false){OwnerConfirmed=true};
var longer=detail with{Duration=5090,Cid=1300};
var normal=original with{Reason="开放浏览"};
var start=new NativeTrafficEdit(uid,33,original.Bvid,71,2,new string('B',64),1199,2000,5090,
    NativeTrafficEdit.Editing,time);
var waiting=start.Outcome(NativeEditOutcome.Submitted,time);
var due=time.AddMinutes(30);
int count=0;
void Check(bool ok,string message){
    if(!ok)throw new Exception(message);
    Console.WriteLine("PASS "+message);count++;
}
void Block(Action work,string title){
    try{work();}catch(InvalidDataException){Check(true,title);return;}
    throw new Exception("未阻止 "+title);
}
Check(NativeReview.TrafficAffected(0,"稿件流量受到影响"),"准确识别平台主状态另一种措辞");
Check(!NativeReview.TrafficAffected(0,"开放浏览 · 昨日稿件流量受影响")&&!NativeReview.TrafficAffected(0,"稿件流量受到影响 · 已解除"),"历史说明和已恢复不触发");
Check(!NativeTrafficEdit.Allowed(original with{Reason="稿件流量受影响 · 版权争议"}),"涉及其他原因不自动操作");
Check(start.Outcome(NativeEditOutcome.NeedsAttention,time).Phase==NativeTrafficEdit.Held,"未登录不改投");
Check(start.Outcome(NativeEditOutcome.Unconfirmed,time)==start,"回执丢失不重发");
Check(start.Outcome(NativeEditOutcome.Unavailable,time).Phase==NativeTrafficEdit.Alternate,"明确不可换源才使用关联投稿");
Check(waiting.Phase==NativeTrafficEdit.Waiting&&waiting.Accepted==time,"受理时间写入状态");
Block(()=>waiting.Outcome(NativeEditOutcome.Submitted,time.AddSeconds(3)),"拒绝重复受理");
Check(waiting.Observe(original,longer,due.AddMinutes(-1),due)==waiting,"第 29 分钟不操作");
Check(waiting.Observe(original,longer,due.AddMilliseconds(-1),due.AddMinutes(1))==waiting,"到期使用到期前最后一毫秒的旧快照也不能改投");
Check(waiting.Observe(original,longer,due,due).Phase==NativeTrafficEdit.Alternate,"满 30 分钟且仍限流转第二档");
Check(waiting.Observe(normal,longer,due,due).Phase==NativeTrafficEdit.Restored,"恢复正常不重发、不删除");
Check(waiting.Observe(original,detail,due,due)==waiting,"原时长未变化不误判为换源完成");
Check(waiting.Observe(original,longer with{Cid=detail.Cid},due,due)==waiting,"原 CID 不能仅凭增加的时长认定换源");
Check(start.Observe(original,longer,due,due) is {Phase:NativeTrafficEdit.Waiting} recovered&&recovered.Accepted==due,
    "换源回执丢失后仅在新时长回读确认时重新计时");
foreach(var pair in new (string,NativeArchiveReadback)[]{
    ("不同 BVID",longer with{Bvid="BV0000000188"}),("不同 AID",longer with{Aid=188}),("不同账号",longer with{Uid=12}),
    ("仍审核中",longer with{State=-30}),("处理中",longer with{Pending=true}),("未知 CID",longer with{Cid=null}),
    ("另一集",longer with{Title="第3话"}),("详情缺失",longer with{Duration=null}),("增加了分 P",longer with{Parts=2}),
    ("另有审核问题",longer with{Explanation="版权问题"}),("时长不符",longer with{Duration=5080})})
    Check(waiting.Observe(original,pair.Item2,due,due)==waiting,pair.Item1+"不改投");
Check(waiting.Observe(original,longer,due,due.AddMinutes(41))==waiting,"过期目录不操作");
Check(waiting.Observe(original,longer,due,due.AddSeconds(-1))==waiting,"未来快照不操作");
Check(waiting.Observe(normal,longer with{Status="稿件流量受影响"},due,due)==waiting,"单稿显示受影响不误判恢复");
var saved=JsonSerializer.Deserialize<NativeTrafficEdit>(JsonSerializer.Serialize(waiting));
Check(saved==waiting&&saved.Observe(original,longer,due,due).Phase==NativeTrafficEdit.Alternate,"序列化后 30 分钟复查不断档");
var root=Directory.CreateTempSubdirectory("xuji-edit-test-");
try{
    if(Path.GetPathRoot(root.FullName)?.StartsWith("C:",StringComparison.OrdinalIgnoreCase)!=false)throw new Exception("测试请使用非系统盘 TEMP");
    RuntimePaths.TestDirectory=root.CreateSubdirectory("资料").FullName;
    var media=new MediaFolders(root.CreateSubdirectory("原片").FullName,root.CreateSubdirectory("成片").FullName);
    var database=RuntimePaths.Database;
    CreatorDirectory Snapshot(DirectoryVideo v)=>new(DateTimeOffset.UtcNow,[v],[new(71,show,0,1,[v.Aid],true)],1);
    var reports=Path.Combine(Path.GetDirectoryName(database)!,"重复目录检查");
    var prior=Snapshot(original);
    var locked=original with{Aid=901,State=-4};
    var before=prior with{Videos=[original,locked]};
    var after=Snapshot(normal) with{Videos=[normal,locked with{Aid=902}]};
    Check(NativeArchiveHistory.Changes(before,after) is {} delta&&delta.Contains("新见 1")&&
        delta.Contains("信息变化 1")&&delta.Contains("本轮未见 1（原锁定 1）")&&delta.Contains("尚未判定删除"),
        "总数不变仍按稿件核查，锁定消失不等同已删除");
    Check(NativeArchiveHistory.Changes(before,after with{Videos=[locked,original]})==null&&
        NativeArchiveHistory.Changes(before,after with{Videos=[normal,normal]})==null,"顺序变化与重复编号不推断删除");
    var lost=prior with{Captured=DateTimeOffset.UtcNow,Seasons=[]};
    Check(NativeArchiveHistory.Changes(prior,lost) is {} loss&&loss.Contains("本轮未见合集 1")&&
        !loss.Contains("已解散"),"只有合集消失也要提示，不擅自认定解散");
    var incident=lost with{Videos=[original with{State=-4,Reason="已锁定"}]};
    Check(NativeArchiveHistory.Changes(prior,incident) is {} change&&change.Contains("公开转锁定 1")&&
        change.Contains("本轮未见合集 1"),"原稿锁定与合集缺失独立统计");
    Check(NativeArchiveHistory.Changes(prior,lost with{Pages=3})==null,"缺页目录不推断合集消失");
    Check(await NativeArchiveHistory.SaveChangedAsync(reports,uid,prior,default)&&
        !await NativeArchiveHistory.SaveChangedAsync(reports,uid,Snapshot(original),default)&&
        await NativeArchiveHistory.SaveChangedAsync(reports,uid,Snapshot(normal),default)&&
        await NativeArchiveHistory.SaveChangedAsync(reports,uid,Snapshot(normal) with{Seasons=[]},default)&&
        Directory.GetFiles(reports,"*.json").Length==3,"相同回读不重复写入，状态和入集变化保留历史");
    NativeReview reserved;
    NativeAutoSlot grant;
    using(var db=new Store(database)){
        db.UpsertLibraryShow("test",show,show,[],"71");
        db.SaveBangumiCalendar([new(101,show,show,3,2026)]);
        db.BindBangumi("test",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),media);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        var orig=new NativePost(uid,71,2,title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(orig);
        db.AdvancePost(db.AdvancePost(orig,"已受理",33,original.Bvid),"已公开入集并核序");
        var snapshot=Snapshot(original);
        db.ObserveReviews(uid,snapshot);
        var working=db.NativeReviews(uid).Single();
        Check(working.Restricted&&!working.CanSubmitRevision,"首次限流只允许原稿第一档");
        var first=Path.Combine(MediaLibraryPaths.PrepareFolder(NativeReviewMedia.OutputFolder(uid)),"first.mp4");
        File.WriteAllText(first,"fixture-only");
        db.SaveRevision(working,new(first,new string('B',64),new MediaInfo(5090,1920,1080,true,"yuv420p")){
            Source="原片.mp4",SourceWidth=1920,SourceHeight=1080},new string('D',64));
        var draft=db.NativeReviews(uid).Single();
        Check(!Store.TrafficDirectoryMatches(draft,snapshot with{Videos=[original,original with{Aid=34,Bvid="BV0000000034"}]},DateTimeOffset.UtcNow),
            "同名并列旧稿不可自动换源");
        Check(!Store.TrafficDirectoryMatches(draft,Snapshot(normal),DateTimeOffset.UtcNow),"候选生成后状态恢复保留原稿");
        Check(!Store.TrafficDirectoryMatches(draft,snapshot with{Seasons=[]},DateTimeOffset.UtcNow),"没有完整入集证明不自动换源");
        Block(()=>db.ReserveTrafficEdit(draft,detail with{Uid=3},5090,snapshot,grant),"错误账号不登记换源");
        Block(()=>db.ReserveTrafficEdit(draft,detail with{Copyright=2},5090,snapshot,grant),"不同投稿授权不登记换源");
        var hold=db.RecordTrafficOutcome(db.ReserveTrafficEdit(draft,detail,5090,snapshot,grant),NativeEditOutcome.NeedsAttention);
        Check(db.RestoreUnsentEdits(uid+1,Snapshot(original))==0&&db.RestoreUnsentEdits(uid,Snapshot(normal))==0&&
            db.NativeReviews(uid).Single()==hold,"补登只允许处理同账号仍受影响的未传输稿件");
        var restored=db.RestoreUnsentEdits(uid,Snapshot(original));
        var repaired=db.NativeReviews(uid).Single();
        Check(restored==1&&repaired==draft&&repaired.Restricted&&repaired.CanEdit&&
            repaired.Output==first&&repaired.Digest==draft.Digest&&repaired.Edit==null,
            "未发送的编辑保留原稿及已核实成片，不降级为普通新稿或重复出片");
        draft=repaired;
        var oldPart=detail with{Status="稿件流量受到影响"};
        var currentPost=db.NativePosts(uid).Single();
        var staged=db.PlanTrafficEdit(draft,detail,5090,snapshot,grant);
        Check(db.NativeReviews(uid).Single()==draft&&staged.Edit?.Phase==NativeTrafficEdit.Editing,
            "后台传输前的计划不创建编辑回执，也不占用原稿");
        Check(NativeCreator.SameTrafficTarget(staged,snapshot,Snapshot(original),DateTimeOffset.UtcNow),
            "无关集同步后可保留同一集修订计划");
        Check(!NativeCreator.SameTrafficTarget(staged,snapshot,Snapshot(normal),DateTimeOffset.UtcNow)&&
              !NativeCreator.SameTrafficTarget(staged,snapshot,Snapshot(original) with{Seasons=[]},DateTimeOffset.UtcNow)&&
              !NativeCreator.SameTrafficTarget(staged,snapshot,Snapshot(original) with{Seasons=[snapshot.Seasons[0] with{Title="另一季"}]},DateTimeOffset.UtcNow),
            "稿件已恢复、合集缺失或改名都不能沿用传输");
        Block(()=>db.BeginStagedEdit(currentPost,draft,staged,detail,Snapshot(normal),grant,1300,1199),
            "提交时原稿已恢复则拒绝发送");
        Block(()=>db.BeginStagedEdit(currentPost,draft,staged,detail,snapshot,grant,1300,88),
            "提交时旧 CID 变化则拒绝发送");
        Block(()=>db.BeginStagedEdit(currentPost,draft,staged,detail,snapshot,grant,1199,1199),
            "拒绝相同 CID 并回滚临时记录");
        Check(db.NativeReviews(uid).Single()==draft,"拒绝后仍保留原来未发送的修订成片");
        var v2=db.BeginStagedEdit(currentPost,draft,staged,detail,snapshot,grant,1300,1199);
        Block(()=>db.BeginStagedEdit(currentPost,draft,staged,detail,snapshot,grant,1300,1199),"同一编辑只能领取一次最终提交");
        db.NoteOriginalDecision(v2,"edit_response_21001");
        db.FinishOriginalEdit(v2,NativeEditOutcome.Unconfirmed);
        Check(!db.RestoreRejectedPayload(currentPost,v2,oldPart),"当前格式即使明确拒绝也不能循环提交");
        Check(v2.PendingEdit?.PayloadRevision==3,"新格式仅发送一次");
        var legacy=v2 with{PendingEdit=v2.PendingEdit! with{PayloadRevision=2}};
        typeof(Store).GetMethod("WriteReview",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
            .Invoke(db,[legacy]);
        Check(!db.RestoreRejectedPayload(currentPost,legacy,oldPart with{OwnerConfirmed=false,OwnerOmitted=true,CorroboratedEdit=legacy.PendingEdit})&&
            !db.RestoreRejectedPayload(currentPost,legacy,oldPart with{Pending=true})&&
            !db.RestoreRejectedPayload(currentPost,legacy,oldPart with{Cid=1300})&&
            !db.RestoreRejectedPayload(currentPost,legacy,oldPart with{Uid=333})&&
            !db.RestoreRejectedPayload(currentPost,legacy,detail),"错误账号、已变更、在审、已恢复时均不重试");
        Check(!db.RestoreRejectedPayload(currentPost,legacy,detail,Snapshot(normal))&&
            !db.RestoreRejectedPayload(currentPost,legacy,detail,snapshot),"旧目录或已恢复的目录不得重试");
        Check(db.RestoreRejectedPayload(currentPost,legacy,detail,Snapshot(original))&&!db.RestoreRejectedPayload(currentPost,legacy,oldPart)&&
            db.NativeReviews(uid).Single()==draft,"仅旧参数拒绝且已回读原编号才能重排，保留同一成片");
        reserved=db.ReserveTrafficEdit(draft,detail,5090,snapshot,grant);
        Check(db.RestoreUnsentEdits(uid,Snapshot(original))==0,"回执丢失不因重新登录而重发");
        Check(!reserved.CanEdit&&reserved.Edit?.Phase==NativeTrafficEdit.Editing,"先持久占位再操作");
        Block(()=>db.ReserveTrafficEdit(draft,detail,5090,snapshot,grant),"重复任务不可领取");
    }
    using(var db=new Store(database)){
        Check(reserved==db.NativeReviews(uid).Single(),"关闭重开资料库后仍有原稿和换源凭证");
        var interrupted=Snapshot(original with{State=-30,Reason="审核中"});
        db.ObserveReviews(uid,interrupted);
        var pending=db.NativeReviews(uid).Single();
        Check(pending.Edit==reserved.Edit&&!pending.CanEdit&&!pending.CanSubmitLinked,"审核中保留占位且不可发新稿");
        db.ObserveReviews(uid,Snapshot(original));
        var alternate=db.RecordTrafficOutcome(db.NativeReviews(uid).Single(),NativeEditOutcome.Unavailable);
        Check(alternate.Action==NativeReview.Second&&alternate.Output==""&&!alternate.CanSubmitLinked,"第二档必须重新从原片出片");
        var second=Path.Combine(NativeReviewMedia.OutputFolder(uid),"second.mp4");
        File.WriteAllText(second,"second-fixture-only");
        db.SaveRevision(alternate,new(second,new string('C',64),new MediaInfo(16500,1920,1080,true,"yuv420p")){
            Source="原片.mp4",SourceWidth=1920,SourceHeight=1080},new string('D',64));
        var row=db.NativeReviews(uid).Single();
        var item=db.TrafficItem(row,Snapshot(original),grant);
        Check(item!=null&&grant.Includes(item)&&!row.CanSubmitRevision&&row.CanSubmitLinked,"只交给同一连续流程的新稿入口");
        Check(!grant.Includes(item! with{LinkedGrant=null}),"外部 JSON 与普通按钮不能冒用关联授权");
        var replacement=new NativePost(uid,71,2,title,new string('C',64),0,"","传输中",DateTimeOffset.UtcNow);
        Block(()=>db.ClaimPost(replacement,row),"无连续授权不能覆盖公开回执");
        var origin=db.ReplacementOrigin(row,db.Shows().Single(),101);
        Check(origin is {Kind:NativeTrafficEdit.Linked,OriginalAid:33},"生成精确新旧编号链");
        db.ClaimPost(replacement,row,grant);
        var accepted=db.AdvancePost(replacement,"已受理",55,"BV0000000055",row,origin);
        db.AdvancePost(accepted,"已公开入集并核序");
        var newer=normal with{Aid=55,Bvid=accepted.Bvid};
        var current=Snapshot(newer) with{Videos=[original,newer]};
        db.ObserveReviews(uid,current);
        var one=NativeReplacementCleanup.Preview(db,uid,current).Single();
        Check(one.Ready&&one.Original.Aid==33&&one.Replacement.Aid==55,"仅确认新稿正常公开已入集核序且旧稿仍明确限流后允许清理 · "+one.Blocked);
        Check(!NativeReplacementCleanup.Preview(db,uid,current with{Videos=[normal,newer]}).Any(x=>x.Ready),"旧稿已正常恢复禁止自动删");
        var affected=newer with{Reason=signal};
        var limited=current with{Videos=[original,affected]};
        db.ObserveReviews(uid,limited);
        var latest=db.NativeReviews(uid).Single(r=>r.Aid==55);
        Check(!latest.CanEdit&&!latest.CanSubmitLinked&&!NativeReplacementCleanup.Preview(db,uid,limited).Any(x=>x.Ready),
            "第二档仍受限保留两稿、停止追加，不循环");
        var old=db.NativeReviews(uid).Single(r=>r.Aid==33);
        Check(old.Digest==accepted.Sha256&&old.Restricted,"保留旧稿对应回执");
        var checkPage=JsonSerializer.Serialize(new{code=0,total=1,rows=new[]{new{aid=33,bvid=original.Bvid,title,state=0,reason="开放浏览"}}});
        bool blocked=false;
        try{await NativeCreator.RecheckArchives(Snapshot(original),_=>Task.FromResult(checkPage),()=>{},old);}
        catch(InvalidDataException){blocked=true;}
        Check(blocked,"传输间状态码不变但流量恢复，最终提交前阻断");
        TrafficReturnTests.Run(db,database,original,detail,longer,Check);
        db.Stop();
    }
    Console.WriteLine($"PASS {count} 项 · 零网络、零真实投稿");
}finally{
    RuntimePaths.TestDirectory=null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))&&
       root.Name.StartsWith("xuji-edit-test-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        root.Delete(true);
}
