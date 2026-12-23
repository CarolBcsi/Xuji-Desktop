using System.Text.Json;
using Xuji.Core;

const string Show="日历测试番季";
const long Uid=99;
if(args.Length!=0)throw new ArgumentException();
var name="XujiRepairPlan-"+Guid.NewGuid().ToString("N");
var temp=Directory.CreateDirectory(Path.Combine(@"E:\",name));
try{
    Run(temp.FullName);
}finally{
    RuntimePaths.TestDirectory=null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if(temp.Parent?.FullName==@"E:\"&&temp.Name==name&&!temp.Attributes.HasFlag(FileAttributes.ReparsePoint))
        temp.Delete(true);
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
RepairIndexChecks.Run(db,current,plan,Check);
Check(plan is {Ready:true,LocalOnly:true,Uid:Uid,ShowId:"test",Subject:101,Season:1,Collection:71,OriginalCollection:71,Episode:3}
    &&plan.Original==original&&plan.Evidence!=""&&plan.Blocked=="","同一合集仍在集内的历史公开锁定稿只可本地备片");
var missing=current with{Seasons=[group with{Count=0,Members=[]}],Videos=[original with{State=-2,Reason="已退回"}]};
Check(Plan(missing) is {Ready:true,LocalOnly:true},"已离开原合集的退回稿可按公开历史核实");
Check(Plan(missing with{Videos=[original with{State=-2,Reason="审核退回 · 字幕缺失"}]}).Ready,"明确素材问题仅安排本地备片");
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
db.SaveReturn(Uid,null,pending,true);
Check(db.ReadRepair("test",1,3) is {Ready:false},"重绑事务提交后旧索引立即停止领取");
var updated=current with{Captured=DateTimeOffset.UtcNow,Seasons=[group with{Id=72}]};
Check(!Plan(updated).Ready,"已重绑但恢复未完成时暂停");
db.SaveReturn(Uid,pending,pending with{Done=true,Confirmed=[5]});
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
