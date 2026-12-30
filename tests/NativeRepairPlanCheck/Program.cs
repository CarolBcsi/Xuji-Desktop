using System.Text.Json;
using Xuji.Core;

const string Show="日历测试番季";
const long Uid=99;
if(args.Length!=0)throw new ArgumentException();
var parent=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
if(!parent.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("请设置 E 盘隔离临时目录");
var temp=Directory.CreateTempSubdirectory("XujiRepairPlan-");
try{
    Run(temp.FullName);
}finally{
    RuntimePaths.TestDirectory=null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if(temp.Parent?.FullName==parent&&temp.Name.StartsWith("XujiRepairPlan-",StringComparison.Ordinal)&&
       !temp.Attributes.HasFlag(FileAttributes.ReparsePoint)&&
       !temp.EnumerateFileSystemInfos("*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=0,IgnoreInaccessible=false})
           .Any(f=>f.Attributes.HasFlag(FileAttributes.ReparsePoint)))temp.Delete(true);
}

static void Run(string root){
RuntimePaths.TestDirectory=root;
using var db=new Store(RuntimePaths.Database);
db.UpsertLibraryShow("test",Show,Show,[],"71");
db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
db.BindBangumi("test",101);
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
var now=DateTimeOffset.UtcNow;
var original=new DirectoryVideo(3,"BV0000000003",$"第3话【{Show}】【简中字幕】",-4,"已锁定");
var group=new DirectorySeason(71,Show+" 周三更新",0,1,[3],true);
var current=new CreatorDirectory(now,[original],[group],1);
var prior=current with{Captured=now.AddDays(-1),Videos=[original with{State=0,Reason="公开"}]};
string reports=Directory.CreateDirectory(Path.Combine(root,"CreatorReports")).FullName;
void Report(CreatorDirectory data,long uid=Uid){
    string path=Path.Combine(reports,$"{uid}-{Guid.NewGuid():N}.json");
    File.WriteAllText(path,JsonSerializer.Serialize(new{Uid=uid,Snapshot=data}));
    using var input=File.OpenRead(ShelfFiles.Manifest(reports,Path.GetFileName(path)));
    NativeArchiveHistory.Read(input,uid);
}
NativeRepairItem Plan(CreatorDirectory data)=>NativeRepairPlan.Build(db,Uid,data).Single(x=>x.Original.Aid==3);
void Check(bool ok,string why){
    if(!ok)throw new InvalidOperationException(why);
    Console.WriteLine("PASS "+why);
}
Check(!Plan(current).Ready,"首次锁定无公开证据");
Report(prior,100);
Report(prior with{Captured=now});
Report(prior with{Seasons=[group with{Complete=false}]});
Check(!Plan(current).Ready,"其他账号、同时刻与不完整报告均不能证明公开");
Report(prior);
var plan=Plan(current);
if(!plan.Ready)throw new InvalidOperationException(plan.Blocked);
MemberProbeChecks.Run(db,(report)=>Report(report),Check);
RepairIndexChecks.Run(db,current,plan,Check);
Check(plan is {Ready:true,LocalOnly:true,Uid:Uid,ShowId:"test",Subject:101,Season:1,Collection:71,OriginalCollection:71,Episode:3}
    &&plan.Original==original&&plan.Evidence!=""&&plan.Blocked=="","同一合集仍在集内的历史公开锁定稿只可本地备片");
var missing=current with{Seasons=[group with{Count=0,Members=[]}],Videos=[original with{State=-2,Reason="已退回"}]};
Check(Plan(missing) is {Ready:true,LocalOnly:true},"已离开原合集的退回稿可按公开历史核实");
Check(Plan(missing with{Videos=[original with{State=-2,Reason="审核退回 · 字幕缺失"}]}).Ready,"明确素材问题仅安排本地备片");
Check(Plan(missing with{Videos=[original with{State=-2,Reason="审核退回 · 素材缺失"}]}).Ready,"素材缺失进入单集补档，不停整番");
Check(!Plan(missing with{Videos=[original with{State=-2,Reason="审核退回 · 字幕缺失 · 举报投诉"}]}).Ready,"原因部分有平台限制即阻断");
Check(!Plan(current with{Videos=[original with{Title=null!}]}).Ready,"当前标题缺失不推断");
Check(!Plan(current with{Videos=[original with{Aid=3},original with{Aid=4}]}).Ready,"同一 BVID 对应不同 AID 时阻断");
Check(!Plan(current with{Seasons=[group,group with{Id=84,Title="另一部番"}]}).Ready,"同一稿件出现在不同合集中时阻断");
Check(!Plan(current with{Pages=2}).Ready,"当前缺页阻断");
Check(!Plan(current with{Videos=[original with{Reason="版权限制"}]}).Ready,"版权原因转人工");
Check(Plan(current with{Videos=[original with{Reason="已锁定 · 稿件中发现问题。"}]}) is {Ready:true,LocalOnly:true},
    "平台锁定通用提示与同账号原公开证据允许本地备片");
Check(!Plan(current with{Videos=[original with{Reason="已锁定 · 稿件中发现问题。 · 权利限制"}]}).Ready,
    "通用提示不可盖过具体限制");
Check(!Plan(current with{Videos=[original with{Reason=""}]}).Ready,"无原因转人工");
foreach(var why in new[]{"审核退回 · 举报投诉","稿件流量受影响","限额不足","存在著作权争议","未知","性暗示","仅自见","请勿重复投稿","暂不支持重投"}){
    var blocked=Plan(current with{Videos=[original with{Reason=why}]});
    Check(!blocked.Ready&&blocked.Blocked.Length>0,"原因待人工核对 "+why);
}
Check(!Plan(current with{Videos=[original with{Bvid="BV0000000004"}]}).Ready,"BVID 改变阻断");
Check(!Plan(current with{Videos=[original with{Title=original.Title+" 周三更新"}]}).Ready,"同名标题变更也须重新核对");
Check(!Plan(current with{Videos=[original with{Title="第3话第4话【日历测试番季】"}]}).Ready,"多个集号不推断");
Check(!Plan(current with{Seasons=[group with{Id=77}]}).Ready,"同名换号不能推定重绑");
Check(!Plan(current with{Seasons=[group,group with{Id=78,Count=0,Members=[]}]}).Ready,"同名多合集阻断");
Check(!Plan(current with{Seasons=[group with{Complete=false}]}).Ready,"当前成员待核阻断");
Check(!Plan(current with{Captured=now.AddHours(-1)}).Ready,"过期目录阻断");
Check(!Plan(current with{Captured=now.AddHours(1)}).Ready,"未来目录阻断");
Check(NativeRepairPlan.Build(db,101,current).All(x=>!x.Ready),"同台不同账号不能共享证据");
Check(NativeRepairPlan.Build(db,Uid,current with{Videos=[original with{State=0}]}).Length==0,"当前公开稿不进入计划");
db.SetScopePaused("show","test",true);
Check(!Plan(current).Ready,"暂停的番不可领取");
db.SetScopePaused("show","test",false);
foreach(var state in new[]{0,-30,-6,-4}){
    var other=original with{Aid=4,Bvid="BV0000000004",State=state};
    Check(!Plan(current with{Videos=[original,other]}).Ready,$"同集另一稿状态 {state} 阻断");
}
var v5=original with{Aid=5,Bvid="BV0000000005",Title=$"第5话【{Show}】【简中字幕】",State=-2,Reason="退回"};
var job=new NativePost(Uid,71,5,v5.Title,"fixture",0,"","传输中",now.AddHours(-1));
db.ClaimPost(job);
var accepted=db.AdvancePost(job,"已受理",5,v5.Bvid);
var fifth=current with{Captured=DateTimeOffset.UtcNow,Videos=[v5],Seasons=[group with{Members=[5]}]};
NativeRepairItem Fifth()=>NativeRepairPlan.Build(db,Uid,fifth).Single();
Check(!Fifth().Ready,"单独已受理回执不证明公开");
db.ObserveReviews(Uid,fifth with{Videos=[v5 with{State=0,Reason="公开"}]});
fifth=fifth with{Captured=DateTimeOffset.UtcNow};
Check(Fifth().Ready&&Fifth().Evidence.Contains("回执"),"同一原稿既有回执及通过记录证明公开");
var before=db.NativePosts(Uid);
var reviews=db.NativeReviews(Uid);
var stateBefore=db.Control();
var restore=new MissingSeasonPlan("test",101,group.Title,71,71,[new(5,v5.Bvid,v5.Title,5)],"",[]);
var pending=new ReturnState(restore,72,"","",0,false,false);
object session=new();
db.IndexPublished(session,Uid,current);
db.IndexRepairPlan(session,Uid,current,[plan]);
Check(db.ReadRepair("test",1,3)==plan,"重绑前已索引原合集");
Check(db.HistoricalRepairTargets(Uid,current) is [var historic]&&historic==plan,"可按完整旧目录定点回查历史原稿");
var keys=plan.InspectionKeys();
Check(keys.Post.Aid==3&&keys.Post.Sha256==""&&keys.Post.Updated==default&&keys.Review.Passed&&
    keys.Review.Action==NativeReview.Repair&&!db.NativePosts(Uid).Contains(keys.Post),
    "核对身份不伪造本机文件指纹、不新增本机已受理回执");
var detail=new NativeCreator.EditInspection("NeedsAttention","copyright_restricted",-4,true,true,true,true,true,
    false,true,true,true,true,false,1003);
{
var lost=current with{Seasons=[],Videos=[original with{Reason="已锁定 · 稿件中发现问题。"}]};
var probe=Plan(lost);
Check(probe is {CanInspect:true,Ready:false,MemberProbe:true},"合集消失且原稿锁定时仍可只读核查同一账号的公开历史");
db.IndexPublished(session,Uid,lost);
db.IndexRepairPlan(session,Uid,lost,[probe]);
Check(db.HistoricalInspectionTargets(Uid,lost).SequenceEqual([probe])&&
    db.HistoricalRepairTargets(Uid,lost).Length==0&&!db.ReadRepair("test",1,3)!.Ready,
    "合集未见只核对原稿，不能领取修订或新投");
Check(!Plan(lost with{Videos=[original with{Bvid="BV0000001000"}]}).CanInspect&&
    !Plan(lost with{Seasons=[group with{Id=75}]}).CanInspect&&
    !Plan(lost with{Videos=[original,original with{Aid=8,Bvid="BV0000000008"}]}).CanInspect&&
    !Plan(lost with{Pages=3}).CanInspect,"身份、同名合集、同集重复、目录缺页冲突均阻止推断");
Check(!db.SaveHistoricalInspection(probe,lost,detail with{OwnerConfirmed=false})&&
    !db.SaveHistoricalInspection(probe,lost,detail with{ReasonCode="edit_allowed",Decision="EligibleForAttempt"})&&
    !db.ReadRepair("test",1,3)!.Ready,"核对旧合集不能从编辑标志产生新授权");
Check(db.SaveHistoricalInspection(probe,lost,detail with{OwnerLinkMatches=true})&&db.HistoricalEvidence(probe)?.Prohibited==true&&
    db.HistoricalRepairTargets(Uid,lost).Length==0&&db.NativePosts(Uid).SequenceEqual(before),
    "旧合集中的版权限制可保存，无新增投稿回执");
}
PausedRepairChecks.Run(root,Show,Uid,current,plan,detail,Check);
db.IndexPublished(session,Uid,current);
db.IndexRepairPlan(session,Uid,current,[plan]);
Check(db.HistoricalEvidence(plan)==null&&!db.SaveHistoricalInspection(plan,current,detail with{OwnerConfirmed=false})&&
    !db.SaveHistoricalInspection(plan,current,detail with{State=0}),"账号未核实或状态已变化时不记录结论");
Check(db.SaveHistoricalInspection(plan,current,detail)&&db.HistoricalEvidence(plan) is {Prohibited:true} proof&&
    !proof.Candidate&&proof.Display.Stage=="权利限制"&&!proof.Due(proof.Observed.AddHours(11))&&
    proof.Due(proof.Observed.AddHours(12)),"历史权利限制区分普通锁定，降低重复检查频率");
Check(db.HistoricalProhibitions(Uid).Any(p=>p is {Collection:71,Episode:3,Aid:3,ShowId:"test",Subject:101,Season:1}&&
    p.Proof.Identity==HistoricalRepairEvidence.Key(plan)&&p.Proof.Code=="copyright_restricted")&&
    !db.HistoricalProhibitions(Uid+1).Any(p=>p.Collection==71&&p.Episode==3),"历史禁投证据绑定账号、合集、集号、原稿及条目");
var vanished=current with{Videos=[],Seasons=[group with{Count=0,Members=[]}]};
var folders=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"成片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
string raw=MediaLibraryPaths.EpisodePath(folders.Download,Show,3);
Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
using(var sample=File.Create(raw))sample.SetLength(2*1024*1024);
var noCollection=current with{Seasons=[]};
var listedLock=NativeLibraryQueue.Build(db,noCollection,Uid,default);
Check(listedLock.Holds.Any(h=>h is {Collection:"71",Episode:3,Stage:"权利限制"}&&h.Reason.Contains("原合集未见")&&
         h.Reason.Contains("版权限制")&&h.Reason.Contains("av3"))&&
    !listedLock.Pending.Any(p=>p.Collection==71&&p.Raw.Episode==3)&&
    !listedLock.Schedule.Any(p=>p.Collection=="71"&&p.Episode==3)&&
    !listedLock.Snapshot.Queue.Items.Any(i=>i.Collection=="71"&&i.Episode==3),
    "仍在账号的锁定历史稿按已核实的原因展示和保护，不被缺合集提示遮盖");
bool OldLabel(CreatorDirectory snapshot,long uid=Uid)=>NativeLibraryQueue.Build(db,snapshot,uid,default)
    .Holds.Any(h=>h.Collection=="71"&&h.Episode==3&&h.Reason.Contains("原合集未见"));
Check(!OldLabel(noCollection,Uid+1)&&!OldLabel(current)&&
    !OldLabel(noCollection with{Seasons=[group with{Id=81}]})&&
    !OldLabel(noCollection with{Videos=[original with{State=0,Reason="公开"}]})&&
    !OldLabel(noCollection with{Videos=[original with{Bvid="BV0000000013"}]})&&
    !OldLabel(noCollection with{Videos=[original with{Title="已改名"}]})&&
    !OldLabel(noCollection with{Videos=[original with{Reason="待确认"}]}),
    "换号、原合集回来、移入其他合集、重新公开、换稿或新原因均不用旧标签");
var guarded=NativeLibraryQueue.Build(db,vanished,Uid,default);
Check(guarded.Files==1&&guarded.Holds.Any(h=>h is {Collection:"71",Episode:3,Stage:"权利限制"}&&h.Reason.Contains("av3"))&&
    !guarded.Pending.Any(p=>p.Collection==71&&p.Raw.Episode==3)&&
    !guarded.Snapshot.Queue.Items.Any(i=>i.Collection=="71"&&i.Episode==3)&&
    !guarded.Holds.Any(h=>h.Collection=="71"&&h.Episode!=3&&h.Stage=="权利限制")&&
    !NativeLibraryQueue.Build(db,vanished,Uid+1,default).Holds.Any(h=>h.Collection=="71"&&h.Stage=="权利限制"),
    "原稿从目录消失时同账号同集保留权利限制，本地原片不进入新稿队列，其他账号不继承");
var watchOwner=db.Shows().Single(x=>x.Id=="test");
db.IndexPublished(session,Uid,vanished);
var receiptCount=db.NativePosts(Uid).Length;
Check(db.WatchRenderRestriction(watchOwner,101,1,3)?.Stage=="权利限制"&&
    db.WatchRenderRestriction(watchOwner,101,1,1)==null&&db.WatchRenderRestriction(watchOwner,101,2,3)==null&&
    db.WatchRenderRestriction(watchOwner,102,1,3)==null&&db.WatchRenderRestriction(watchOwner with{Season="81"},101,1,3)==null,
    "网站原稿消失后下载保留但不转新片，精确到原账号、番、季、合集和集号");
db.IndexPublished(session,Uid+1,vanished);
Check(db.WatchRenderRestriction(watchOwner,101,1,3)==null,"其他账号不继承消失稿件的禁止准备记录");
db.IndexPublished(session,Uid,current with{Videos=[original with{State=0,Reason="公开"}]});
Check(db.WatchRenderRestriction(watchOwner,101,1,3)==null&&db.NativePosts(Uid).Length==receiptCount,
    "原稿恢复公开不沿用旧限制，也不改写回执");
db.IndexPublished(session,Uid,current);
db.IndexRepairPlan(session,Uid,current,[plan]);
// Recreate a legacy database with only the per-AID proof.
Report(current);
using(var old=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={RuntimePaths.Database}")){
    old.Open();
    using var drop=old.CreateCommand();
    drop.CommandText="DROP TABLE native_history_prohibitions";
    drop.ExecuteNonQuery();
}
Check(db.HistoricalProhibitions(Uid).Any(p=>p.Collection==71&&p.Episode==3&&p.Proof.Identity==HistoricalRepairEvidence.Key(plan))&&
    !db.HistoricalProhibitions(Uid+1).Any(),"旧目录报告必须与原稿及账号完整指纹一致才保留禁投");
Check(db.HistoricalEvidence(plan with{Subject=102})==null&&db.HistoricalEvidence(plan with{Collection=72})==null&&
    db.HistoricalEvidence(plan with{Original=original with{Title="改标题"}})==null&&
    db.HistoricalEvidence(plan with{Original=original with{Reason="原因变化"}})==null,"重绑、改标题和原因变化不能沿用旧结论");
var submitted=new NativeEditReceipt(1004,now,true,1003);
Check(submitted.ReadInterval(now)==TimeSpan.FromSeconds(10)&&
    (submitted with{Accepted=false}).ReadInterval(now)==TimeSpan.FromSeconds(30)&&
    submitted.ReadInterval(now.AddMinutes(15))==TimeSpan.FromMinutes(2)&&
    submitted.ReadInterval(now.AddHours(1))==TimeSpan.FromMinutes(10)&&
    submitted.ReadInterval(now.AddDays(1))==TimeSpan.FromMinutes(30),"已受理编辑优先回查，长时未确认的旧稿逐步降频");
var ok=detail with{Decision="EligibleForAttempt",ReasonCode="edit_allowed",ReasonMatches=true};
Check(HistoricalRepairEvidence.From(plan,ok with{OriginalCopyright=false},now) is
    {Candidate:false,Code:"original_not_confirmed"},"已确认转载的历史稿不能按自制排片或另投");
Check(HistoricalRepairEvidence.From(plan,ok,now) is {Candidate:true,Prohibited:false,Code:"edit_attempt"}&&
    HistoricalRepairEvidence.From(plan,ok with{ReasonCode="edit_attempt"},now) is {Candidate:true}&&
    HistoricalRepairEvidence.From(plan,ok with{Decision="Unavailable",ReasonCode="edit_disabled"},now) is {Candidate:true,Code:"edit_disabled"},
    "明确可编辑、允许尝试、明确关闭编辑分别识别");
Check(HistoricalRepairEvidence.From(plan,ok with{PendingReview=true},now) is {Candidate:false,Code:"under_review"}&&
    HistoricalRepairEvidence.From(plan,ok with{SinglePart=false},now) is {Candidate:false}&&
    HistoricalRepairEvidence.From(plan,ok with{Cid=null},now) is {Candidate:false}&&
    HistoricalRepairEvidence.From(plan,ok with{ReasonMatches=false},now) is {Candidate:false},"审核中或身份信息不完整时不补投");
var trafficPlan=plan with{MemberProbe=true,Original=plan.Original with{State=0,Reason="稿件流量受影响 · 稿件中发现问题。"}};
var observed=ok with{State=0,ConfirmedEditCategory=27,ConfirmedTrafficSeconds=1200};
var platform3=observed with{Decision="NeedsAttention",ReasonCode="copyright_type_3",HasCopyright=false,
    OwnerLinkMatches=true,HasDuration=true,TrafficAffected=true,PublicNormal=false,HasEditFlag=false,
    ConfirmedEditCategory=null,ConfirmedTrafficSeconds=null,Rights=new(3,"number","empty",3,true,[],null,[])};
var seen=HistoricalRepairEvidence.From(trafficPlan,platform3,now)!;
var later=now.AddMinutes(10);
var stable=HistoricalRepairEvidence.From(trafficPlan,platform3,later,seen)!;
Check(seen.Code=="copyright_type_3_seen"&&seen.Due(later)&&!seen.Due(now.AddMinutes(9))&&
    stable.Code=="copyright_type_3_stable"&&!stable.Candidate&&!stable.Due(later.AddHours(5))&&
    stable.Due(later.AddHours(6))&&(seen with{Code="rights_unverified"}).Due(now),
    "旧版模糊诊断立即复查，同版本两次确认平台类型 3 且同 CID 才降低频率");
Check(HistoricalRepairEvidence.From(trafficPlan,platform3,later,seen with{Identity="prior-release"})?.Due(later.AddMinutes(10))==true&&
    HistoricalRepairEvidence.From(trafficPlan,platform3,later,seen with{Cid=9999})?.Due(later.AddMinutes(10))==true&&
    HistoricalRepairEvidence.From(trafficPlan,platform3,now,seen)?.Due(later)==true&&
    HistoricalRepairEvidence.QueryKey(trafficPlan with{Uid=100},seen.Code)!=seen.Identity&&
    HistoricalRepairEvidence.QueryKey(trafficPlan with{Original=trafficPlan.Original with{Reason="开放浏览"}},seen.Code)!=seen.Identity,
    "换版本、换号、目录状态变化、换 CID 或同一读数重复保存都不能延迟复查");
foreach(var probe in new[]{platform3 with{PendingReview=true},platform3 with{TrafficAffected=false,PublicNormal=true},
    platform3 with{Cid=null},platform3 with{HasEditFlag=true},platform3 with{Rights=null},
    platform3 with{Rights=platform3.Rights with{DirectoryMatches=false}}})
    Check(HistoricalRepairEvidence.From(trafficPlan,probe,later,seen) is {Candidate:false} fast&&fast.Due(later.AddMinutes(10)),
        "审核中、已公开正常、无 CID、权限变化或目录不符时保留及时回查");
foreach(var (probe,why) in new (NativeCreator.EditInspection,string)[]{
    (observed with{SinglePart=false},"not_single_part"),(observed with{HasStatus=false},"status_missing"),
    (observed with{Cid=0},"cid_missing"),(observed with{HasCategory=false},"category_missing"),
    (observed with{ConfirmedEditCategory=null,OriginalCopyright=false},"original_not_confirmed"),
    (observed with{ConfirmedTrafficSeconds=null,HasDuration=false},"duration_missing"),
    (observed with{ConfirmedTrafficSeconds=100000},"duration_invalid"),
    (observed with{ConfirmedEditCategory=null,ConfirmedTrafficSeconds=null,ReasonCode="edit_disabled",Decision="Unavailable"},"inspect_edit_disabled"),
    (observed with{ConfirmedEditCategory=null,ReasonCode="edit_flags_inconsistent",Decision="NeedsAttention"},"edit_flags_inconsistent"),
    (observed with{ConfirmedEditCategory=null,ReasonCode="metadata_incomplete",Decision="NeedsAttention"},"metadata_incomplete"),
    (observed with{ReasonCode="traffic_changed",Decision="NeedsAttention"},"traffic_changed")
}){
    var stored=HistoricalRepairEvidence.From(trafficPlan,probe,now);
    Check(stored is {Candidate:false,Prohibited:false}&&stored.Code==why&&stored.Display.Message.Length>0&&
        !stored.Due(now.AddMinutes(9))&&stored.Due(now.AddMinutes(10)),"历史流量详情缺项可区分且不给提交资格 · "+why);
}
Check(HistoricalRepairEvidence.From(trafficPlan,observed with{Decision="NeedsAttention",ReasonCode="secret=fixture"},now)
    is {Code:"unverified",Candidate:false},"未知原因不回显任何上游内容");
Check(HistoricalRepairEvidence.From(trafficPlan,observed,now) is {Code:"edit_attempt",Candidate:true},
    "同一历史稿的完整确认仍可进入原稿修订");
Check(db.HistoricalRepairTargets(Uid+1,current).Length==0&&db.HistoricalRepairTargets(Uid,current with{
    Videos=[original with{Bvid="BV0000000099"}]}).Length==0,"跨账号、换稿不能使用旧索引");
db.SetPermission("test","upload",false);
Check(db.HistoricalRepairTargets(Uid,current).Length==0&&!db.SaveHistoricalInspection(plan,current,ok),"关闭投稿后忽略尚未完成的定点回读");
db.SetPermission("test","upload",true);
db.SaveReturn(Uid,null,pending,true);
Check(db.ReadRepair("test",1,3) is {Ready:false},"重绑事务提交后旧索引立即停止领取");
var updated=current with{Captured=DateTimeOffset.UtcNow,Seasons=[group with{Id=72}]};
Check(!Plan(updated).Ready,"已重绑但恢复未完成时暂停");
var afterRemoval=vanished with{Captured=DateTimeOffset.UtcNow,Seasons=[vanished.Seasons[0] with{Id=72}]};
void CheckReboundHold(string phase){
    var locked=NativeLibraryQueue.Build(db,afterRemoval with{Videos=[original]},Uid,default);
    Check(locked.Holds.Any(h=>h is {Collection:"72",Episode:3,Stage:"权利限制"}&&h.Reason.Contains("av3"))&&
        !locked.Holds.Any(h=>h.Collection=="72"&&h.Episode==3&&h.Reason.Contains("原合集未见"))&&
        !locked.Pending.Any(p=>p.Collection==72&&p.Raw.Episode==3),
        phase+"仍存在的历史稿以旧编号核对锁定原因，新合集存在时不显示缺合集");
    var held=NativeLibraryQueue.Build(db,afterRemoval,Uid,default);
    Check(held.Holds.Any(h=>h is {Collection:"72",Episode:3,Stage:"权利限制"}&&h.Reason.Contains("av3"))&&
        !held.Pending.Any(p=>p.Collection==72&&p.Raw.Episode==3)&&
        !held.Snapshot.Queue.Items.Any(i=>i.Collection=="72"&&i.Episode==3)&&
        !NativeLibraryQueue.Build(db,afterRemoval,Uid+1,default).Holds.Any(h=>h.Stage=="权利限制"),
        phase+"只沿用旧合集的同账号单集保护，不能因换号或删稿重复投稿");
}
CheckReboundHold("恢复中");
db.SaveReturn(Uid,pending,pending with{Done=true,Confirmed=[5]});
CheckReboundHold("恢复后");
db.ReadHome(()=>{
    var refused=reviews.Single(r=>r.Aid==5) with{Reason=NativeReview.OriginalCopyrightRestriction};
    typeof(Store).GetMethod("WriteReview",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
        .Invoke(db,[refused]);
    var held=NativeLibraryQueue.Build(db,afterRemoval,Uid,default);
    Check(held.Holds.Any(h=>h is {Collection:"72",Episode:5,Stage:"权利限制"}&&h.Reason.Contains("av5"))&&
        !held.Holds.Any(h=>h.Collection=="72"&&h.Stage=="权利限制"&&h.Episode is not (3 or 5)),
        "本机投稿沿用原稿的单集限制，不因重建后删稿而清除，不影响其他集");
    var back=afterRemoval with{Captured=DateTimeOffset.UtcNow,Videos=[v5 with{State=0,Reason="公开"}]};
    Check(!NativeLibraryQueue.Build(db,back,Uid,default).Holds.Any(h=>h.Collection=="72"&&h.Episode==5&&h.Stage=="权利限制"),
        "原稿重新公开后走正常入集核对，不保留消失状态");
});
Check(db.HistoricalEvidence(plan with{Collection=72})==null,"历史保护不等于新编号上的编辑或另投授权");
Check(Plan(updated) is {Ready:true,OriginalCollection:71,Collection:72},"完成恢复可核实旧合集的历史公开证据");
Check(db.ReadRepair("test",1,3) is not {Ready:true},"恢复完成不能直接复活旧索引");
var renamed=updated with{Seasons=[updated.Seasons[0] with{Title=Show+" 周五更新"}]};
db.IndexPublished(session,Uid,renamed);
db.IndexRepairPlan(session,Uid,renamed,NativeRepairPlan.Build(db,Uid,renamed));
Check(db.ReadRepair("test",1,3) is {Ready:true,OriginalCollection:71,Collection:72,LocalOnly:true},
    "重绑后同番更改更新日可按新目录读取历史稿，仍只备片");
var unrelated=updated with{Seasons=[updated.Seasons[0] with{Title="另一部番"}]};
db.IndexPublished(session,Uid,unrelated);
db.IndexRepairPlan(session,Uid,unrelated,NativeRepairPlan.Build(db,Uid,unrelated));
Check(db.ReadRepair("test",1,3) is {Ready:false},"恢复后合集改为其它番名，阻断原计划");
Store.ClearPublished(session);
fifth=fifth with{Seasons=[group with{Id=72,Members=[5]}]};
Check(Fifth() is {Ready:true,OriginalCollection:71,Collection:72},"完成恢复可核实旧合集的公开回执");
Check(!Plan(updated with{Seasons=[updated.Seasons[0],group with{Count=0,Members=[]}]}).Ready,"旧合集重新出现时停止关联");
db.RecordSeasonRemoval(Uid,new(71,group.Title,3,1,3,original.Bvid,original.Title,"","","",""),4,1,2,false);
Check(!Plan(updated).Ready&&Plan(updated).Blocked.Contains("移出"),"原合集人工移出记录在重绑后仍生效");
Check(db.NativePosts(Uid).SequenceEqual(before)&&db.NativeReviews(Uid).SequenceEqual(reviews)&&db.Control()==stateBefore&&
    db.NativePosts(Uid).Single()==accepted,"原稿回执、复核与运行状态未变");
using var cancel=new CancellationTokenSource();
cancel.Cancel();
try{NativeRepairPlan.Build(db,Uid,current,cancel.Token);throw new Exception("未响应取消");}
catch(OperationCanceledException){Console.WriteLine("PASS 已取消不读报告");}
}
