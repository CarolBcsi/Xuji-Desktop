using Xuji.Core;

if (args.Length==3&&args[0]=="--snapshot") {
    SnapshotAudit.Inspect(args[1],args[2]);
    return;
}

var folder=Directory.CreateTempSubdirectory("XujiMembershipAudit-").FullName;
RuntimePaths.TestDirectory=folder;
using var db=new Store(Path.Combine(folder,"audit.db"));
const string name="星港 第二季";
db.UpsertLibraryShow("harbor",name,name,[],"72");
db.SaveBangumiCalendar([new(101,name,name,3,2026)]);
db.BindBangumi("harbor",101);
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("harbor",key,true);
DirectoryVideo Video(long id,int ep)=>new(id,"BV"+id.ToString("D10"),$"第{ep}话【{name}】【简中字幕】",0,"");
var first=Video(1,1);
var second=Video(2,2);
var data=new CreatorDirectory(DateTimeOffset.UtcNow,[first,second],[new(72,name,0,1,[1],true)],1);
int passed=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine($"PASS {++passed} {label}");}
NativeMembershipItem[] Plan(CreatorDirectory? d=null)=>NativeMembershipAudit.Plan(db,99,d??data);
void Block(CreatorDirectory d,string reason)=>Check(Plan(d).All(p=>!p.Ready&&p.Blocked.Length>0),reason);
var rows=Plan();
Check(rows.Length==2&&rows.All(p=>p.Ready)&&rows[0].Member&&rows[0].Action=="核序"&&!rows[1].Member&&rows[1].Action=="补入并核序",
    "无上传队列和投稿回执时，账号历史稿件仍可审计入集及核序");
Check(rows.All(p=>p.Uid==99&&p.ShowId=="harbor"&&p.Subject==101&&p.Collection==72),"精确绑定身份与当前授权");
Check(db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0,"只读审计不伪造投稿和审核链");
Block(data with{Captured=DateTimeOffset.UtcNow.AddMinutes(-41)},"拒绝过期目录");
Block(data with{Pages=2},"拒绝不完整稿件分页");
Block(data with{Videos=[first,second,Video(3,2)]},"同集多稿阻断整个目标合集核序");
var duplicate=Plan(data with{Videos=[first,second,Video(3,2)]});
Check(!duplicate.Single(p=>p.Video.Aid==2).Ready,"未入集的同集重复也会阻断补入");
Check(!Plan(data with{Videos=[first,second with{State=-2}]}).Single(p=>p.Video.Aid==2).Ready,"退回稿不补入");
Check(!Plan(data with{Seasons=[data.Seasons[0],new(73,"其他",0,1,[2],true)]}).Single(p=>p.Video.Aid==2).Ready,"已有其他合集不能迁移");
Block(data with{Seasons=[]},"缺合集不自动猜测或创建");
Block(data with{Seasons=[data.Seasons[0] with{Title="星港 第三季"}]},"季号不匹配阻断");
Block(data with{Seasons=[data.Seasons[0],new(73,name,0,0,[],true)]},"同名合集不唯一阻断");
db.SetPermission("harbor","upload",false);
Block(data,"关闭上传授权后历史稿件也不能操作");
db.SetPermission("harbor","upload",true);
Check(!Plan(data with{Videos=[first,second with{Title="第2话【未知番剧】"}]}).Single(p=>p.Video.Aid==2).Ready,"未知番名给出阻断");
Check(db.NativePosts(99).Length==0,"全部检查仍无投稿回执写入");
var series=new CreatorQueueItem(1,"72",name,3,$"第3话『{name}』","example.mp4","done","pending",false,false,false,false,null,true);
var locked=data with{Videos=[first with{State=-4,Reason="已锁定 · 稿件中发现问题。"},second with{State=-2,Reason="退回"}],
    Seasons=[data.Seasons[0] with{Count=2,Members=[1,2]}]};
Check(CreatorDirectoryPlan.Evaluate(locked,series).Action=="已匹配","两集锁定或退回不能代替三集终局停投判断");
Check(CreatorDirectoryPlan.Evaluate(locked,series with{Episode=2,Title=second.Title}).Action=="疑似同集","同集退回仍须经修订流程");
Check(CreatorDirectoryPlan.Evaluate(locked with{Videos=[locked.Videos[0] with{Reason="权利人投诉，禁止投稿"},locked.Videos[1]]},series)
    .Action=="需复核","明确权利限制仍阻断");
var typo=first with{Title="【星港】第二季 地1话"};
var historical=data with{Videos=[typo,second]};
Check(ExistingOrder.Episode(typo.Title)==1&&Plan(historical).All(p=>p.Ready)&&
    CreatorDirectoryPlan.Evaluate(historical,series).Action=="已匹配","历史终端错字集号与排序、查重一致");
Check(ExistingOrder.Episode("异世界大地4话")==0&&ExistingOrder.Episode("第3话 地4话")==0&&
    ExistingOrder.Episode("星港 地4话 预告")==0,"不猜测混合集号、词内地字和非终端错字");
LegacyQuotedTitle.Verify(db,Check);
db.ReserveManualEdit(new(99,72,name,0,"",0,false,DateTimeOffset.UtcNow.ToString("O")));
Block(data,"手动解散待核优先于自动补入");
var show="Dreamland";
db.UpsertLibraryShow("dream",show,show,[],"85");
db.SaveBangumiCalendar([new(101,name,name,3,2026),new(109,show,"梦境世界",6,2026)]);
db.BindBangumi("dream",109);
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("dream",key,true);
var translated=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(11,"BV1234567811","【梦幻之境】第1话【中文字幕】",0,""),
     new(12,"BV1234567812","【梦幻之境 Dreamland】第2话【简中字幕】",0,""),
     new(13,"BV1234567813","第3话『梦幻之境 Dreamland』【简中字幕】",0,"")],
    [new(85,"梦幻之境 周天更新",0,3,[11,12,13],true)],1);
var next=series with{Collection="85",Show=show,Episode=4,Title="第4话『梦幻之境 Dreamland』【简中字幕】"};
CreatorDirectoryPlan Decide(CreatorDirectory d)=>CreatorDirectoryPlan.Evaluate(d,next,aliases:NativeAlias.For(db,"85",d));
var spoken=translated.Videos;
Check(Decide(translated).Action=="已匹配"&&Plan(translated).All(v=>v.Ready)&&
    ExistingOrder.Audit(translated,db).Single().Protection=="","同编号同番多集双语标题可确认旧中文名并核序");
Check(Decide(translated with{Videos=[..spoken,new(14,"BV1234567814","【梦幻之境】第4话",0,"")]}).Action=="疑似漏入集",
    "旧中文同集游离稿不重复投");
Check(Decide(translated with{Videos=[spoken[0],spoken[1],spoken[2] with{State=-4}]}).Action!="已匹配",
    "仅一条已公开双语标题不足为证");
Check(Decide(translated with{Videos=[spoken[0],spoken[1],spoken[2] with{Title="第3话『梦幻之境 Dreamland 第二季』"}]}).Action!="已匹配",
    "不同季双语名不能成为证据");
Check(Decide(translated with{Seasons=[translated.Seasons[0],new(86,"梦幻之境",0,0,[],true)]}).Action!="已匹配",
    "同名多合集不能引入新别名");
Check(!NativeAlias.For(db,"85").Contains("梦幻之境")&&
    !NativeAlias.For(db,"85",translated with{Captured=DateTimeOffset.UtcNow.AddHours(-1)}).Contains("梦幻之境"),
    "双语证据不持久化且过期后不可用");
db.UpsertLibraryShow("other","梦幻之境","梦幻之境",[],"86");
Check(Decide(translated).Action!="已匹配","停用的其他番也保留别名占位");
const string dotted="星河倪亚‧利斯顿漫游记";
db.UpsertLibraryShow("dotted",dotted,dotted,[],"95");
db.SaveBangumiCalendar([new(150,dotted,dotted,6,2026)]);
db.BindBangumi("dotted",150);
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("dotted",key,true);
var dottedSet=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(51,"BV1234567851","星河倪亚‧利斯顿漫游记 第1集",0,""),
     new(52,"BV1234567852","第2话『星河倪亚‧利斯顿漫游记』【简中字幕】",0,"")],
    [new(95,"全25集【星河倪亚·利斯顿 漫游记】【简中字幕】周二更新",0,1,[51],true)],1);
Check(Plan(dottedSet) is [{Ready:true,Member:true},{Ready:true,Member:false}],
    "人名连接号、空格和更新日不同的历史标题与新回执匹配");
Check(Plan(dottedSet with{Seasons=[dottedSet.Seasons[0] with{Title="星河倪亚·利斯顿 漫游记 第二季"}]}).All(i=>!i.Ready),
    "统一连接号仍要求同季");
Check(Plan(dottedSet with{Seasons=[dottedSet.Seasons[0] with{Title="星河倪亚·利斯顿 漫游记！"}]}).All(i=>!i.Ready),
    "可能区分续作的叹号仍有效");
db.UpsertLibraryShow("competitor","星河倪亚・利斯顿 漫游记","星河倪亚・利斯顿 漫游记",[],"99");
Check(Plan(dottedSet).All(i=>!i.Ready),"统一人名连接号不能跨越多个番剧间的冲突");
Console.WriteLine($"离线审计 {passed} 项通过");
