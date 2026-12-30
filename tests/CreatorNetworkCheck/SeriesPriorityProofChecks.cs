using System.IO;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void SeriesPriorityProofChecks(CreatorQueueItem ordinary){
        var original=RuntimePaths.TestDirectory??throw new InvalidOperationException("只允许隔离测试");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(original,"整部逐集对账")).FullName;
        const long uid=8220;
        const string title="浮岛假日",show="seriesproof",key="752";
        const int subject=5104;
        try{
            using var db=new Store(RuntimePaths.Database);
            db.UpsertLibraryShow(show,title,title,[],key);
            db.SaveBangumiCalendar([new(subject,title,title,1,2026)]);
            db.BindBangumi(show,subject);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            DirectoryVideo Video(int ep,int state=0,string reason="开放浏览")=>
                new(200+ep,"BV"+ep.ToString("D10"),$"第{ep}话『{title}』【简中字幕】",state,reason);
            CreatorDirectory DirectoryFor(DirectoryVideo[] rows,params int[] members)=>new(DateTimeOffset.UtcNow,rows,
                [new(752,title,0,members.Length,members.Select(ep=>200L+ep).ToArray(),true)],1);
            var empty=DirectoryFor([]);
            var full=DirectoryFor([Video(1),Video(2),Video(3)],1,2,3);
            var order=db.ChangeUploadPriority(uid,UploadPriorityOrder.Empty,key,0,false,null,empty);
            var slot=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
            var control=db.Control();
            Check(!slot.PriorityTurn.Allows(ordinary)&&slot.PriorityTurn.Allows(752,1),
                "重开后第一次排片前没有完成凭据，只能领取优先作品");
            try{slot.RequirePriorityClaim(uid,ordinary);throw new Exception("内核放过其他作品");}
            catch(PrioritySelectionChangedException){}
            UploadPriorityTurn Inspect(CreatorDirectory data,ManualUploadQueueEntry[]? removed=null,NativeQueuePlan? plan=null){
                var checkedOrder=db.CheckSeriesPriorities(uid,order,data,removed??[],plan);
                return slot.PriorityTurn=UploadPriorityTurn.For(checkedOrder,[ordinary],[]);
            }
            UploadSeriesAudit Report()=>slot.PriorityTurn.Order.Report(key)??throw new Exception("缺少整部报告");
            Check(Inspect(empty).Active&&Report().Hold.Contains("已播"),"没有可靠总数、排期或来源时保留整部优先");
            Check(Inspect(DirectoryFor([Video(1)],1)).Active&&Report().Hold.Contains("已播"),
                "无总数和播出范围时，账号只有个别旧公开稿不能证明已经追平");
            typeof(Store).GetMethod("RecordEpisodeMetadata",Flags)!.Invoke(db,[subject,3]);
            Check(!Inspect(full).Active&&Report() is {Waiting:false,Total:3,Count:3,Skipped:0}&&
                slot.AllowsNewUpload(uid,full,ordinary)&&!slot.AllowsNewUpload(uid,full with{},ordinary)&&
                !slot.AllowsNewUpload(uid+1,full,ordinary),"逐集公开入集且已核序后放行，换目录或换账号不可沿用");
            var two=DirectoryFor([Video(1),Video(3)],1,3);
            Check(Inspect(two).Active&&Report().Pending.Keys.SequenceEqual([2])&&
                !slot.AllowsNewUpload(uid,two,ordinary)&&slot.AllowsNewUpload(uid,two,752,2),
                "合集有末集和前集也不能掩盖中间缺口，本部仍能继续");
            ManualUploadQueueEntry[] removed=[new(key,2,true,0)];
            Check(!Inspect(two,removed).Active&&Report().Skipped==1&&Report().Summary.Contains("已排除")&&
                new UploadPriorityTurn(slot.PriorityTurn.Order.ForDirectory(uid,two,[]),int.MaxValue).Active,
                "仅显式移出可跳过，恢复后立即失去放行依据");
            var pending=new LocalQueueEntry(new(show,2,"2.mp4",32,DateTime.UtcNow),subject,1,752,title,"cut.mp4","第2话","缺口","简中");
            var local=new NativeQueuePlan(null!,[pending],0,0,0,[]);
            Check(Inspect(two,plan:local).Active&&Report().Pending[2]=="待出片"&&
                Report().Detail.Contains("等待出片完成")&&
                Inspect(two,plan:local with{Pending=[],Schedule=[new(key,show,subject,1,title,2,"第2话",
                    CreatorQueueWorkflowStates.WaitingDownload,"待下载","")]}).Active&&Report().Pending[2]=="缺原片待下载"&&
                Report().Detail.Contains("查看选源"),
                "原片未就绪和等待出片分别说明，均不视为完成");
            var rights=new NativePlannedEpisode(key,show,subject,1,title,2,"第2话",CreatorQueueWorkflowStates.Blocked,
                "权利限制","SENSITIVE");
            NativeQueuePlan Planned(NativePlannedEpisode entry)=>local with{Pending=[],Schedule=[entry]};
            var locked=DirectoryFor([Video(1),Video(2,-4,"已锁定"),Video(3)],1,3);
            Check(Inspect(locked,plan:Planned(rights)).Active&&Report().Detail.Contains("权利限制 2 集")&&
                Report().Detail.Contains("未解决前不重投")&&!Report().Detail.Contains("SENSITIVE")&&
                Inspect(locked,plan:Planned(rights with{Season=2})).Active&&Report().Pending[2]=="已锁定"&&
                Inspect(locked,plan:Planned(rights with{Subject=subject+1})).Active&&Report().Pending[2]=="已锁定",
                "原稿详情能解释锁定，不能套用其他季、条目或回显原始原因");
            Check(Inspect(two,plan:local with{Pending=[],Holds=[new(key,show,title,2,"权利限制","SENSITIVE","SENSITIVE.mp4")]}).Active&&
                Report().Pending[2]=="权利限制"&&!Report().Detail.Contains("SENSITIVE")&&
                Inspect(two,plan:Planned(rights with{Stage="来源暂停",State=CreatorQueueWorkflowStates.WaitingDownload})).Active&&
                Report().Detail.Contains("来源暂停 2 集")&&Report().Detail.Contains("查看选源"),
                "历史限制和暂不可用的原片有明确下一步，不展示文件名或外部诊断");
            Check(Inspect(full with{Pages=2}).Active&&Inspect(full with{Videos=[Video(1),Video(2)]}).Active&&
                Inspect(full with{Seasons=[full.Seasons[0] with{Complete=false}]}).Active&&
                Inspect(full with{Seasons=[full.Seasons[0] with{Title="浮岛假日 第二季"}]}).Active&&
                Inspect(DirectoryFor(full.Videos,1,3,2)).Active&&Inspect(full with{Captured=DateTimeOffset.UtcNow.AddHours(-1)}).Active,
                "缺页、缺 AID、成员不全、错季、乱序和过期目录都不释放普通排片");
            var waiting=DirectoryFor([Video(1,-2,"退回 · 色情"),Video(2,-4,"版权限制"),Video(3,-1,"审核中")]);
            Check(Inspect(waiting).Active&&Report().Detail.Contains("涉色情待处理 1")&&
                Report().Detail.Contains("版权限制 2")&&Report().Detail.Contains("审核中 3"),
                "整部优先同时列出涉色情、版权受限和审核中集，不代为解除限制");
            Check(Report().Detail.Contains("打码审阅")&&Report().Detail.Contains("未解决前不重投")&&
                Report().Detail.Contains("等待平台结果")&&!slot.AllowsNewUpload(uid,waiting,ordinary),
                "涉色情、版权和正常审核分别说明下一步，不因展示原因释放其他作品");
            Check(Report().WaitBreakdown=="权利限制 1 · 单集停投 1 · 平台处理中 1",
                "整部等待向工作台展示分类数量，不回显审核原文");
            var mixed=new UploadSeriesAudit(12,12,0,"",new Dictionary<int,string>{
                {1,"涉色情待处理"},{5,"涉色情待处理"},{8,"涉色情待处理"},{6,"权利限制"},
                {7,"原稿已删，版权待处理"},{9,"原稿已删，版权待处理"},{10,"版权限制"},{11,"公开限流待处理"}});
            Check(mixed.WaitBreakdown=="权利限制 4 · 单集停投 3 · 公开限流 1"&&mixed.Detail.Contains("仍然公开")&&
                mixed.Waiting&&mixed.Pending.Count==8,"整部优先仍保留限流公开稿，区分权利保护和单集停投");
            var deleted=new UploadSeriesAudit(3,3,0,"",new Dictionary<int,string>{{2,"原稿已删，版权待处理"}});
            Check(deleted.Waiting&&deleted.Detail.Contains("保留删除前的审核原因")&&
                deleted.Detail.Contains("未解决前不重投")&&deleted.Detail.Contains("回执与核序"),
                "明确已删且仍有版权限制时展示原因、处理入口和不重复提交的后果");
            var multiple=new UploadSeriesAudit(40,40,0,"",Enumerable.Range(1,40).ToDictionary(x=>x,_=>"待出片"));
            Check(multiple.Detail.Contains("待出片 1–40 集")&&!multiple.Detail.Contains("另有"),
                "连续缺口合并区间，长篇不截掉第 24 集后的状态");
            Check(Inspect(DirectoryFor(full.Videos,1,3)).Active&&Report().Pending[2]=="尚未入集",
                "已公开但未入集仍需回查");
            db.SaveProof(db.Shows().Single(s=>s.Id==show),1,subject,
                [new(1,1,"2020-01-01"),new(2,2,"2099-01-01"),new(3,3,"2099-01-02")],[]);
            Check(!Inspect(DirectoryFor([Video(1)],1)).Active&&Report() is {Count:1,Total:3}&&
                !Report().Summary.Contains("全 3 集")&&Report().Detail.Contains("第 2 集排期 2099-01-01")&&
                Report().Detail.Contains("未播不算缺集"),"连载未播集只提示下一次排期，不当缺口或显示全剧完成");
            var now=DateTimeOffset.UtcNow;
            var firstAir=UploadSeriesAudit.ScopeAndDate(3,new([],[],3),[new(1,1,"2099-01-01")],[],now,
                out bool upcoming,out var announced);
            var nextSeason=new UploadSeriesAudit(3,firstAir.Length,0,"",new Dictionary<int,string>()){NextAir=announced};
            Check(upcoming&&!nextSeason.Waiting&&nextSeason.Detail.Contains("尚未开播")&&nextSeason.Detail.Contains("第 1 集排期")&&
                UploadSeriesAudit.ScopeAndDate(3,new([1,2,3],[],3),[new(4,4,"2099-01-01")],[],now,out _,out var beyond)
                    .SequenceEqual([1,2,3])&&beyond==null&&
                UploadSeriesAudit.ScopeAndDate(3,new([1],[],3),[new(2,2,"2099-01-01"),new(2,2,"2099-01-02")],
                    [],now,out _,out var conflict).SequenceEqual([1])&&conflict==null,
                "首播前不阻挡普通稿，超出可信集数和冲突排期不当成确定日期");
            Check(UploadSeriesAudit.Scope(12,new([1],[1],12),[],[1,3,13],now,out _).SequenceEqual([1,2,3])&&
                UploadSeriesAudit.Scope(12,new([1],[1,13],12),[],[1,13],now,out _).SequenceEqual([1])&&
                UploadSeriesAudit.Scope(12,new([1],[1,3],12),[new(2,2,"2099-01-01")],[3],now,out _).SequenceEqual([1]),
                "来源落后时按同季已核实工作补中间缺口，异常高集号和明确未播集不越过众数或排期");
            Check(UploadSeriesAudit.Scope(null,new([1],[1,3],null),[],[],now,out _).SequenceEqual([1,3])&&
                !Store.EpisodeMode(null,[new("a",12),new("b",13)],false).Reliable&&
                Store.EpisodeMode(null,[new("a",12),new("b",12),new("c",13)],false).Reliable,
                "未知总数按已证实的播出和来源核对，平票不能证明整部完结");
            var receipt=new NativePost(uid,752,1,Video(1).Title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(receipt);
            var submit=db.AdvancePost(receipt,"提交待核");
            Check(Inspect(DirectoryFor([Video(1)],1)).Active&&Report().Pending[1]=="提交待核",
                "提交待核不能由同名公开稿替代");
            var accepted=db.AdvancePost(submit,"已受理",201,Video(1).Bvid);
            Check(Inspect(DirectoryFor([Video(1)],1)).Active&&Report().Pending[1]=="受理待核",
                "受理未核的本轮回执继续等待");
            db.AdvancePost(accepted,"已公开入集并核序");
            Check(!Inspect(DirectoryFor([Video(1)],1)).Active&&db.Control()==control,"本轮精确回执核序完成后接回普通稿，不改授权代次");
            var ready=db.ChangeUploadPriority(uid,order,key,0,false,slot,full,true);
            Check(!UploadPriorityTurn.For(ready,[ordinary],[]).Active&&db.UploadPriorities(uid).Targets[0].ReadyOnly&&
                db.UploadPriorities(uid+1).Targets.Count==0,"仅优先可投选择按账号持久化，不改变其他账号");
            slot.Cancel();
            foreach(var (permission,label) in new[]{("upload","投稿已关闭"),("download","下载已关闭"),("tracking","追踪已关闭")}){
                db.SetPermission(show,permission,false);
                var closed=db.CheckSeriesPriorities(uid,order,DirectoryFor([Video(1)],1),[],null);
                Check(closed.Report(key) is {Waiting:true} audit&&audit.Hold==label&&audit.Detail.Contains("我的追番")&&
                    audit.Detail.Contains("仅优先可投")&&UploadPriorityTurn.For(closed,[ordinary],[]).Active,
                    label+"明确指出对应开关和如何继续其他作品，未自动重新授权");
            }
        }finally{RuntimePaths.TestDirectory=original;}
    }
}
