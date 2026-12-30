using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ReceiptIndexCheck(){
        var now=DateTimeOffset.UtcNow;
        const int size=3000;
        var videos=Enumerable.Range(1,size).Select(i=>new DirectoryVideo(i,"BV"+i.ToString("D10"),"样片 "+i,0,"")).ToArray();
        var groups=videos.Chunk(20).Select((chunk,i)=>new DirectorySeason(200+i,"常规 "+i,0,20,chunk.Select(x=>x.Aid).ToArray(),true)).ToArray();
        var directory=new CreatorDirectory(now,videos,groups,60);
        var posts=videos.Select((v,i)=>new NativePost(1,groups[i/20].Id,i%20+1,v.Title,"",v.Aid,v.Bvid,"已受理",now)).ToArray();
        NativeReceiptView[] views=[];
        Measure("receipts-3000",()=>{
            var index=new NativeReceiptIndex(directory);
            views=posts.Select(index.View).ToArray();
        });
        Check(views.Length==size&&views.All(x=>x.Online=="已公开 · 已入集"),"整批回执对应所选合集");
        var post=posts[0] with{Updated=now.AddMinutes(-2)};var video=videos[0];var group=groups[0] with{Count=1,Members=[video.Aid]};
        var single=new CreatorDirectory(now,[video],[group],1);
        string State(CreatorDirectory view)=>NativeReceiptView.From(post,view).Online;
        Check(State(single with{Videos=[video,video with{State=-2}]})=="身份待核","同一 AID 重复出现不采信首条成功记录");
        Check(State(single with{Videos=[video,video with{Aid=2}]})=="身份待核","BV 重复必须重新核实");
        Check(State(single with{Videos=[video with{Aid=2}]})=="身份待核","原 BV 已关联其他 AID 时不得推断原稿消失");
        Check(State(single with{Videos=[]})=="等待回查","单次未返回不会直接判定已删除");
        Check(State(single with{Seasons=[group with{Count=2}]})=="已公开 · 待核入集","合集声明数量与成员不同时保留待核");
        Check(State(single with{Seasons=[group,group with{Id=300}]})=="已公开 · 待核入集","同一稿件多重归属不确认入集");
        Check(State(single with{Seasons=[group,group]})=="已公开 · 待核入集","重复合集标识不确认入集");
        Check(State(single with{Seasons=[group with{Count=2,Members=[1,1]}]})=="已公开 · 待核入集","同一合集重复成员不确认入集");
        Check(State(single with{Videos=[video with{State=-1}]})=="审核中","状态 -1 归审核中");
        Check(NativeReceiptView.From(post with{Aid=0,Bvid="",Stage="提交待核"},single).Online=="未确认受理","未受理占位保持待核");
        Check(State(single)=="已公开 · 已入集","上次异常数据不污染本次核对");
        var empty=single with{Videos=[],Seasons=[]};
        var protectedInfo=new MissingReceiptDiagnostic(post.Aid,post.Collection,post.Episode,"Protected","RightsComplaint",
            "原稿存在权利投诉",now){Evidence=new(0,-100,"Deleted",true,false,[],"已删除，保留原保护")};
        var lookup=typeof(CreatorWorkspace).GetMethod("ReceiptRow",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        JsonElement Snapshot(CreatorDirectory view,MissingReceiptDiagnostic info)=>JsonSerializer.SerializeToElement(
            lookup.Invoke(null,[post,view,new Dictionary<long,NativeReview>(),null,null,info]));
        var removed=Snapshot(empty,protectedInfo);
        Check(removed.GetProperty("onlineState").GetString()=="lookup_pending"&&
              removed.GetProperty("workbenchGroup").GetString()=="protected"&&
              removed.GetProperty("workbenchLabel").GetString()=="原稿保护",
              "MCP 保留平台目录缺失字段，工作台按独立保护记录单列");
        foreach(var invalid in new[]{protectedInfo with{Aid=2},protectedInfo with{Episode=3},
            protectedInfo with{Collection=1000},protectedInfo with{Checked=post.Updated.AddSeconds(-1)},
            protectedInfo with{Checked=now.AddDays(1)},protectedInfo with{Result="Present"}}){
            var res=Snapshot(empty,invalid);
            Check(res.GetProperty("workbenchGroup").GetString()=="missing"&&
                  res.GetProperty("absenceCheck").ValueKind==JsonValueKind.Null,
                  "过期、跨集或无效的旧核对不改变当前回执");
        }
        Check(Snapshot(single,protectedInfo).GetProperty("workbenchGroup").GetString()=="published"&&
              Snapshot(single with{Videos=[]},protectedInfo).GetProperty("workbenchGroup").ValueKind==JsonValueKind.Null&&
              Snapshot(empty with{Captured=now.AddHours(-2)},protectedInfo).GetProperty("workbenchGroup").ValueKind==JsonValueKind.Null,
              "重新出现的稿件采用新目录，不完整或过期目录不输出当前分组");
        foreach(var incomplete in new[]{single with{Captured=now.AddHours(-2)},
                     single with{Seasons=[group with{Complete=false}]},single with{Captured=now.AddMinutes(5)}}){
            var previous=Snapshot(incomplete,protectedInfo);
            var waiting=NativeReceiptIndex.ForJournal(incomplete,NativeRepairPlan.Complete(incomplete));
            Check(waiting.View(post).Online=="目录待同步"&&CreatorLabels.ReceiptStep(waiting.View(post))=="同步账号目录"&&
                waiting.View(post with{Aid=0,Bvid="",Stage="提交待核"}).Online=="未确认受理",
                "桌面同步提示不覆盖未确认受理，也不宣称已公开或已入集");
            Check(previous.GetProperty("localStage").GetString()=="accepted"&&
                previous.GetProperty("onlineState").GetString()=="lookup_pending"&&
                previous.GetProperty("platformState").ValueKind==JsonValueKind.Null&&
                previous.GetProperty("membershipState").GetString()=="unverified"&&
                !previous.GetProperty("collectionDirectoryComplete").GetBoolean()&&
                previous.GetProperty("workbenchGroup").ValueKind==JsonValueKind.Null&&
                previous.GetProperty("absenceCheck").ValueKind==JsonValueKind.Null,
                "过期、未核全、时间异常的目录不输出已公开入集结论");
        }
        JsonElement WithReview(CreatorDirectory view,NativeReview review,MissingReceiptDiagnostic? info=null,
            CreatorWorkspace.ReviewHandoff.Observation? focused=null)=>JsonSerializer.SerializeToElement(
                lookup.Invoke(null,[post,view,new Dictionary<long,NativeReview>{{post.Aid,review}},null,focused,info]));
        bool CanRevise(CreatorDirectory view,NativeReview review,MissingReceiptDiagnostic? info=null,
            CreatorWorkspace.ReviewHandoff.Observation? focused=null)=>WithReview(view,review,info,focused)
                .GetProperty("review").GetProperty("canSubmitRevision").GetBoolean();
        var returned=video with{State=-2,Reason="退回"};
        var rejected=single with{Captured=now.AddSeconds(-1),Videos=[returned]};
        var first=new NativeReview(post.Uid,post.Collection,post.Episode,post.Aid,post.Bvid,post.Title,0,false,NativeReview.First,returned.Reason);
        var lockReason="已锁定 · 稿件中发现问题。";
        var lockedDirectory=single with{Captured=now.AddSeconds(-1),Videos=[video with{State=-4,Reason=lockReason}]};
        var lockedReview=first with{Passed=true,Action=NativeReview.Repair,Reason=lockReason};
        var noVerdict=WithReview(lockedDirectory,lockedReview).GetProperty("review");
        Check(noVerdict.GetProperty("state").GetString()=="lock_check"&&
            !noVerdict.GetProperty("canSubmitRevision").GetBoolean()&&
            !noVerdict.GetProperty("publicationRestricted").GetBoolean(),"通用锁定先核对详情，不能展示为已确认可修订");
        var lockedRights=lockedReview with{Reason=NativeReview.OriginalCopyrightRestriction};
        var prohibited=WithReview(lockedDirectory,lockedRights).GetProperty("review");
        Check(prohibited.GetProperty("state").GetString()=="publication_restricted"&&
            !prohibited.GetProperty("canSubmitRevision").GetBoolean()&&
            prohibited.GetProperty("publicationRestricted").GetBoolean()&&lockedRights.Summary.Contains("版权限制")&&
            !lockedRights.CanSubmitRevision,"曾公开也不能把权利限制展示为可补档");
        var retired=first with{Reason=NativeReview.ConfirmedRemoval};
        var noMember=group with{Count=0,Members=[]};
        var gone=single with{Captured=now.AddSeconds(-1),Videos=[],Seasons=[noMember]};
        var other=videos[1] with{Title=video.Title};
        var revisionIndex=new CreatorWorkspace.ReceiptReviewIndex(gone);
        var missingIndex=new NativeReceiptIndex(gone);
        var held=first with{Action=NativeReview.SexualHold,Reason="色情 · 私有审核原文"};
        var last=first with{Action="末次投稿待核",Attempt=-1};
        var rightsReturn=protectedInfo with{Code="Copyright",ConfirmedRights=true};
        var recorded=WithReview(gone,last,rightsReturn);
        var outcome=recorded.GetProperty("review");
        Check(outcome.GetProperty("state").GetString()=="publication_restricted"&&
            outcome.GetProperty("publicationRestricted").GetBoolean()&&
            !outcome.GetProperty("removalConfirmed").GetBoolean()&&!outcome.GetProperty("canSubmitRevision").GetBoolean()&&
            recorded.GetProperty("workbenchStatus").GetString()=="已删除 · 权利限制"&&
            recorded.GetProperty("platformState").ValueKind==JsonValueKind.Null&&
            recorded.GetProperty("onlineState").GetString()=="lookup_pending",
            "删稿后末次投稿待核不遮蔽同一稿件的明确版权退回，删除证据不授予重投资格");
        var mention=WithReview(gone,last,rightsReturn with{ConfirmedRights=false});
        Check(mention.GetProperty("review").GetProperty("state").GetString()=="removal_protected"&&
            !mention.GetProperty("review").GetProperty("publicationRestricted").GetBoolean()&&
            mention.GetProperty("workbenchStatus").GetString()=="已删除 · 版权待核",
            "只提及版权保持待核，不推定明确限制");
        foreach(var stale in new[]{rightsReturn with{Aid=2},rightsReturn with{Episode=3},
            rightsReturn with{Checked=post.Updated.AddSeconds(-1)},rightsReturn with{Result="Present"}})
            Check(WithReview(gone,last,stale).GetProperty("review").GetProperty("state").GetString()=="receipt_check",
                "失配或过期的保护不能改写本稿状态");
        Check(WithReview(gone,held,rightsReturn).GetProperty("review").GetProperty("state").GetString()=="sexual_hold"&&
            WithReview(single,last,rightsReturn).GetProperty("workbenchGroup").GetString()=="published"&&
            !WithReview(single,last,rightsReturn).GetProperty("review").GetProperty("publicationRestricted").GetBoolean(),
            "单集停投优先，重新出现的稿件不继承缺失信息");
        var pendingReason="审核退回 · 请调整画面后重新提交";
        var pendingPost=post with{Sha256=new string('A',64)};
        var splitCheck=first with{Action=NativeReview.Stop,Attempt=2,Reason=pendingReason,
            AutoSplit=new("test",45,1,post.Collection,post.Episode,Guid.NewGuid(),EpisodeSplit.DefaultSeries,true){
                OriginalAid=post.Aid,Uid=post.Uid,OriginalDigest=pendingPost.Sha256}};
        var pendingView=rejected with{Videos=[returned with{Reason=pendingReason}]};
        JsonElement PendingProjection(CreatorDirectory current,NativePost receipt)=>JsonSerializer.SerializeToElement(
            lookup.Invoke(null,[receipt,current,new Dictionary<long,NativeReview>{{post.Aid,splitCheck}},null,null,null]))
            .GetProperty("review");
        var auto=PendingProjection(pendingView,pendingPost);
        Check(CreatorLabels.Review(splitCheck).StartsWith("待转分 P")&&
            auto.GetProperty("state").GetString()=="episode_split_pending"&&!auto.GetProperty("canSubmitRevision").GetBoolean()&&
            !CreatorLabels.Review(splitCheck with{AutoSplit=null}).StartsWith("待转分 P"),
            "普通末档待转与手动停投分开，待核授权不表示可立即提交");
        Check(PendingProjection(gone,pendingPost).GetProperty("state").GetString()=="series_split_check"&&
            PendingProjection(pendingView,post).GetProperty("state").GetString()=="series_split_check"&&
            PendingProjection(single,pendingPost).GetProperty("state").GetString()=="series_split_check",
            "原稿未见、回执摘要改变或已公开时不沿用待转结论");
        var totals=JsonSerializer.SerializeToElement(CreatorWorkspace.CollectionRow(group,new NativeReceiptIndex(pendingView),
            new[]{pendingPost}.ToLookup(p=>p.Collection),new[]{splitCheck}.ToLookup(x=>x.Collection))).GetProperty("review");
        Check(totals.GetProperty("stopped").GetInt32()==0&&totals.GetProperty("pendingEpisodeSplit").GetInt32()==1,
            "待转分 P 不重复计入单集停投");
        foreach(var bad in new[]{held with{Uid=post.Uid+1},held with{Collection=1+post.Collection},held with{Episode=post.Episode+1},
            held with{Aid=post.Aid+1},held with{Bvid=other.Bvid},held with{Title="旧标题"}}){
            var projected=WithReview(gone,bad).GetProperty("review");
            Check(projected.GetProperty("state").GetString()=="none"&&projected.GetProperty("attempt").ValueKind==JsonValueKind.Null&&
                !projected.GetProperty("canSubmitRevision").GetBoolean(),"MCP 审核字段不套用另一账号、合集、集号或稿件的保护");
        }
        var forbidden=first with{Reason="原稿禁止投稿 · 私有审核原文"};
        var rights=first with{Reason="权利人投诉 · 私有审核原文"};
        foreach(var (review,kind,step) in new[]{(held,"单集停投","停投"),(forbidden,"投稿受限","投稿限制"),
            (rights,"权利限制","授权"),(first with{Reason=NativeReview.OriginalCopyrightRestriction},"权利限制","授权")}){
            foreach(var info in new MissingReceiptDiagnostic?[]{null,protectedInfo}){
                var display=CreatorWorkspace.MissingReviewProtection(post,missingIndex,review,info)!;
                var projected=WithReview(gone,review,info);
                Check(display!=null&&display.Online==(info==null?"目录未见":"已删除")+" · "+kind&&
                    CreatorWorkspace.IsMissingReviewProtection(display.Online)&&
                    CreatorWorkspace.HomeReceiptKey(display)=="protected"&&
                    CreatorWorkspace.MatchesReceiptFilter(display,"protected")&&!CreatorWorkspace.MatchesReceiptFilter(display,"missing")&&
                    CreatorWorkspace.MatchesReceiptFilter(display,"review")&&!CreatorWorkspace.MatchesReceiptFilter(display,"processing")&&
                    CreatorLabels.ReceiptStep(display).Contains(step)&&CreatorLabels.ReceiptNext(display).Contains("暂不重发")&&
                    !display.Message.Contains("私有审核原文")&&!display.Message.Contains("补投")&&
                    (info==null||display.Message.Contains(info.Message))&&
                    projected.GetProperty("onlineState").GetString()=="lookup_pending"&&
                    projected.GetProperty("platformState").ValueKind==JsonValueKind.Null&&
                    projected.GetProperty("workbenchGroup").GetString()=="protected"&&
                    !projected.GetProperty("review").GetProperty("removalConfirmed").GetBoolean()&&
                    !projected.GetProperty("review").GetProperty("canSubmitRevision").GetBoolean(),
                    "独立审核保护保留目录证据，不开放补投 · "+kind+" · "+(info==null?"目录未见":"已删除"));
            }
        }
        foreach(var (review,reason) in new[]{(rights,"权利投诉"),
            (first with{Reason=NativeReview.OriginalCopyrightRestriction},"版权限制")}){
            foreach(var info in new MissingReceiptDiagnostic?[]{null,protectedInfo}){
                var display=CreatorWorkspace.MissingReviewProtection(post,missingIndex,review,info)!;
                Check(display.Message.StartsWith(reason,StringComparison.Ordinal)&&
                    !display.Message.Contains("私有审核原文")&&display.Message.Contains("暂不重发"),
                    "目录消失和删除后保持原稿的具体限制类别 · "+reason);
            }
        }
        foreach(var row in new[]{held with{Uid=2},held with{Collection=999},held with{Episode=9},
            held with{Aid=2},held with{Bvid=other.Bvid},held with{Title="旧标题"},first,retired,first with{Reason="锁定"}})
            Check(CreatorWorkspace.MissingReviewProtection(post,missingIndex,row)==null&&
                WithReview(gone,row).GetProperty("workbenchGroup").GetString()!="protected",
                "不把身份不一致、普通锁定或历史退回判为单集保护");
        foreach(var invalid in new[]{post with{Uid=0},post with{Collection=0},post with{Episode=0},post with{Aid=0},
            post with{Bvid="BV"},post with{Bvid="BV0000?00001"},post with{Title=" "}})
            Check(CreatorWorkspace.MissingReviewProtection(invalid,missingIndex,held with{Uid=invalid.Uid,Collection=invalid.Collection,
                Episode=invalid.Episode,Aid=invalid.Aid,Bvid=invalid.Bvid,Title=invalid.Title})==null,
                "本机回执和审核记录同时缺少有效身份时不归类");
        Check(CreatorWorkspace.MissingReviewProtection(post,new NativeReceiptIndex(single),held)==null&&
            CreatorWorkspace.MissingReviewProtection(post,new NativeReceiptIndex(single with{Videos=[]}),held)==null&&
            CreatorWorkspace.MissingReviewProtection(post,new NativeReceiptIndex(gone with{Videos=[video with{Aid=2}]}),held)==null&&
            CreatorWorkspace.MissingReviewProtection(post,new NativeReceiptIndex(gone with{Videos=[video with{Title="新标题"}]}),held)==null&&
            CreatorWorkspace.MissingReviewProtection(post,NativeReceiptIndex.ForJournal(gone,false),held)==null&&
            WithReview(single,held).GetProperty("workbenchGroup").GetString()=="published",
            "原稿重现、目录保留旧成员、身份冲突或目录过期时不套用消失稿件保护");
        var conflict=gone with{Videos=[other]};
        foreach(var disputed in new[]{WithReview(conflict,last,rightsReturn),
            WithReview(gone,last,rightsReturn,new(video.Bvid,video.Title,0,now)),
            WithReview(gone with{Captured=post.Updated},last,rightsReturn)}){
            Check(disputed.GetProperty("absenceCheck").ValueKind==JsonValueKind.Null&&
                disputed.GetProperty("workbenchStatus").ValueKind==JsonValueKind.Null&&
                !disputed.GetProperty("review").GetProperty("publicationRestricted").GetBoolean()&&
                !disputed.GetProperty("review").GetProperty("canSubmitRevision").GetBoolean(),
                "同名新稿、更新回读和过旧目录均不沿用旧删除诊断，不借此开放重投");
        }
        Check(new CreatorWorkspace.ReceiptReviewIndex(conflict).AbsentHold(post,new NativeReceiptIndex(conflict),held,protectedInfo)
                is {Online:"目录未见 · 单集停投"}&&
            revisionIndex.AbsentHold(post,missingIndex,held,protectedInfo,new(video.Bvid,video.Title,0,now))==null&&
            revisionIndex.AbsentHold(post with{Updated=gone.Captured},missingIndex,held)==null&&
            WithReview(gone with{Captured=now.AddHours(-1)},held).GetProperty("workbenchGroup").ValueKind==JsonValueKind.Null,
            "同名稿保留停投但不能确认删除，新回读、较旧目录和过期目录均不下结论");
        var baseSplit=EpisodeSplit.DefaultSeries;
        var restart=held with{Attempt=-1,Action=NativeReview.ReplacedAction,RestartAid=post.Aid,
            Split=baseSplit,Reason=NativeReview.OwnerSexualHold,
            SeriesRound=new(Guid.NewGuid(),"测试",11,1,"原片",new string('A',64),baseSplit,0,new string('B',64),"[11,12]")};
        var checkedIndex=new CreatorWorkspace.ReceiptReviewIndex(gone,(r,d)=>r==restart&&ReferenceEquals(d,gone));
        Check(restart.NewSplitSubmission&&checkedIndex.ConfirmedRemoval(post,missingIndex,restart),
            "已审阅替换且核心核实本人删除的分 P 能从排片复检进入执行队列");
        var observeAgain=new CreatorWorkspace.ReviewHandoff.Observation(video.Bvid,video.Title,0,now);
        Check(!revisionIndex.ConfirmedRemoval(post,missingIndex,restart)&&
            !checkedIndex.ConfirmedRemoval(post,missingIndex,restart with{Reason="原因已变化"})&&
            !checkedIndex.ConfirmedRemoval(post,missingIndex,restart,rightsReturn)&&
            !checkedIndex.ConfirmedRemoval(post,missingIndex,restart,latest:observeAgain)&&
            !checkedIndex.ConfirmedRemoval(post,missingIndex,restart with{Aid=2})&&
            !checkedIndex.ConfirmedRemoval(post with{Updated=gone.Captured},missingIndex,restart)&&
            !new CreatorWorkspace.ReceiptReviewIndex(conflict,(_,_)=>true)
                .ConfirmedRemoval(post,new NativeReceiptIndex(conflict),restart)&&
            !new CreatorWorkspace.ReceiptReviewIndex(gone,(_,_)=>true).ConfirmedRemoval(post,missingIndex,held),
            "同话冲突、换号、新回读、保护、非分 P 或没有核心证明均不能借用删除资格");
        var multiple=CreatorWorkspace.MissingReviewProtection(post,missingIndex,held with{Reason=rights.Reason});
        Check(multiple is {Online:"目录未见 · 单集停投"}&&multiple.Message.Contains("权利")&&
            multiple.Message.Contains("暂不重发"),"单集停投与独立权利限制同时存在时两项原因都可见");
        foreach(var info in new[]{protectedInfo with{Episode=9},protectedInfo with{Checked=post.Updated.AddSeconds(-1)},
            protectedInfo with{Result="Uncertain"},protectedInfo with{Code="OwnerMismatch"},protectedInfo with{Code="AccountMismatch"},
            protectedInfo with{Code="DeletionConflict"},protectedInfo with{Evidence=protectedInfo.Evidence! with{Status="Conflicting"}},
            protectedInfo with{Evidence=protectedInfo.Evidence! with{ApiCode=-403}}})
            Check(CreatorWorkspace.MissingReviewProtection(post,missingIndex,held,info) is {Online:"目录未见 · 单集停投"},
                "旧核对、归属冲突或不确定诊断不得把目录未见升级为删除");
        foreach(var row in new[]{retired,retired with{Action=NativeReview.Second,Attempt=1},
            retired with{Action=NativeReview.Repair,Passed=true}}){
            var projected=WithReview(gone,row);
            var display=CreatorWorkspace.RemovedRevisionView(missingIndex.View(post),row);
            Check(revisionIndex.ConfirmedRemoval(post,missingIndex,row)&&display.Message.Contains(row.Action)&&
                CreatorWorkspace.MatchesReceiptFilter(display,"revision")&&!CreatorWorkspace.MatchesReceiptFilter(display,"missing")&&
                CreatorLabels.ReceiptNext(display).Contains("审核与修订")&&CreatorLabels.ReceiptStep(display).Contains("修订")&&
                projected.GetProperty("workbenchGroup").GetString()==CreatorWorkspace.HomeReceiptKey(display)&&
                projected.GetProperty("workbenchLabel").GetString()=="移除后待修订"&&
                projected.GetProperty("review").GetProperty("removalConfirmed").GetBoolean()&&
                projected.GetProperty("onlineState").GetString()=="lookup_pending"&&
                projected.GetProperty("platformState").ValueKind==JsonValueKind.Null,
                "已核移除后，桌面与 MCP 保留原审核阶段，不伪造平台状态 · "+row.Action);
        }
        foreach(var row in new[]{WithReview(gone,first),WithReview(single,retired),WithReview(gone,retired,protectedInfo),
            WithReview(gone with{Videos=[other]},retired),WithReview(gone with{Captured=now.AddHours(-1)},retired),
            WithReview(gone with{Captured=post.Updated},retired),
            WithReview(gone,retired with{Episode=3}),WithReview(gone,retired with{Action=NativeReview.SexualHold}),
            WithReview(gone,retired,focused:new(video.Bvid,video.Title,0,now))})
            Check(row.GetProperty("workbenchGroup").GetString()!="revision"&&
                  !row.GetProperty("review").GetProperty("removalConfirmed").GetBoolean(),
                  "重现、缺失待核、保护或身份冲突不能显示为已核移除");
        Check(CanRevise(rejected,first)&&CanRevise(gone,retired)&&
              !CanRevise(rejected with{Videos=[returned with{State=-4,Reason="锁定"}]},first with{Reason="锁定"}),
              "保留退回和确认移除后的判断，单独的锁定标签不能证明允许修订");
        Check(!CanRevise(single,retired)&&!CanRevise(single,first)&&!CanRevise(gone,first)&&
              !CanRevise(gone,retired,protectedInfo)&&!CanRevise(gone with{Videos=[other]},retired)&&
              !CanRevise(rejected with{Videos=[returned,other]},first)&&
              !CanRevise(rejected,first,focused:new(video.Bvid,video.Title,0,now)),
              "原稿重现、缺失未证实、保护、同名冲突或新回读不符时不提示可修订");
        Check(!CanRevise(rejected with{Captured=now.AddHours(-1)},first)&&
              !CanRevise(rejected with{Seasons=[group with{Complete=false}]},first)&&
              !CanRevise(rejected with{Seasons=[noMember,group with{Id=999}]},first)&&
              !CanRevise(rejected with{Videos=[returned with{Title="标题变更"}]},first)&&
              !CanRevise(rejected with{Videos=[returned with{State=-1}]},first),
              "过期、合集未核全、异集合、改题和审核中不沿用历史修订资格");
        foreach(var row in new[]{first with{Uid=2},first with{Collection=999},first with{Episode=9},
            first with{Aid=2},first with{Bvid=other.Bvid},first with{Title="旧标题"},
            first with{Action=NativeReview.SexualHold},first with{Action=NativeReview.Stop}})
            Check(!CanRevise(rejected,row),"审核身份不符或单集停投不能显示可修订");
        Check(!CanRevise(rejected with{Videos=[returned with{Reason="权利人投诉"}]},first with{Reason="权利人投诉"}),
              "明确禁止投稿时，即使本机档位允许修订也必须保留保护");
        JsonElement Summary(CreatorDirectory view)=>JsonSerializer.SerializeToElement(
            CreatorWorkspace.CollectionRow(view.Seasons[0],new NativeReceiptIndex(view),
                posts.ToLookup(p=>p.Collection),Array.Empty<NativeReview>().ToLookup(r=>r.Collection)));
        var checking=Summary(single with{Videos=[video with{State=-1}]}).GetProperty("statusCounts");
        Check(checking.GetProperty("underReview").GetInt32()==1&&checking.GetProperty("unknown").GetInt32()==0,
            "合集统计与回执一致，-1 计入审核中");
        var duplicate=Summary(single with{Videos=[video,video with{State=-2}]});
        Check(!duplicate.GetProperty("directoryComplete").GetBoolean()&&
            duplicate.GetProperty("statusCounts").GetProperty("published").GetInt32()==0,
            "合集统计排除身份冲突的稿件，不能多算已公开");
        Check(!Summary(single with{Videos=[]}).GetProperty("directoryComplete").GetBoolean()&&
            Summary(single).GetProperty("directoryComplete").GetBoolean(),"成员缺失时显示未核全，再出现时恢复");
        var members=JsonSerializer.SerializeToElement(CreatorWorkspace.CollectionMembersSnapshot(1,
            single with{Videos=[video,video with{Aid=2}]},group,[post],0,10));
        Check(members.GetProperty("items")[0].GetProperty("identityState").GetString()=="ambiguous"&&
            members.GetProperty("orderState").GetString()=="unverified","成员详情遇到 BV 冲突不能确认顺序");
        Check(members.GetProperty("directory").GetProperty("version").GetString()==members.GetProperty("expected_version").GetString(),
            "目录摘要和本次读取的版本一致");
    }
}
