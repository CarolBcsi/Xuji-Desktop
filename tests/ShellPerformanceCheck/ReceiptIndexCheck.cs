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
        var retired=first with{Reason=NativeReview.ConfirmedRemoval};
        var noMember=group with{Count=0,Members=[]};
        var gone=single with{Captured=now.AddSeconds(-1),Videos=[],Seasons=[noMember]};
        var other=videos[1] with{Title=video.Title};
        var revisionIndex=new CreatorWorkspace.ReceiptReviewIndex(gone);
        var missingIndex=new NativeReceiptIndex(gone);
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
              CanRevise(rejected with{Videos=[returned with{State=-4,Reason="锁定"}]},first with{Reason="锁定"}),
              "MCP 保留已核实的退回、普通锁定和确认移除后的修订判断");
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
