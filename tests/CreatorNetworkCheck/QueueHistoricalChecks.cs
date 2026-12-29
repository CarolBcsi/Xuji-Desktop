using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // A manual archive was never submitted through Xuji. Its owner inspection
    // is the only predecessor evidence. Do not manufacture a NativePost for it.
    static void QueueHistoricalChecks(){
        var previous=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅允许隔离库");
        foreach(bool repost in new[]{false,true}){
            var session=new object();
            var panel=new AutoQueuePanel();
            var code=repost?"repost_allowed":"edit_attempt";
            try{
                var root=RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(previous,code)).FullName;
                const long owner=98;
                const string name="星海漫步";
                using var db=new Store(RuntimePaths.Database);
                db.UpsertLibraryShow("history",name,name,[],"73");
                db.SaveBangumiCalendar([new(100,name,name,3,2026)]);
                db.BindBangumi("history",100);
                foreach(var p in new[]{"tracking","download","upload"})db.SetPermission("history",p,true);
                var video=new DirectoryVideo(17,"BV0000000017",$"第1话【{name}】【简中字幕】",-2,"已退回 · 音量不符");
                var group=new DirectorySeason(73,name+" 周三更新",0,1,[17],true);
                var view=new CreatorDirectory(DateTimeOffset.UtcNow,[video],[group],1);
                var prior=view with{Captured=view.Captured.AddDays(-1),Videos=[video with{State=0,Reason="公开"}]};
                var reports=Directory.CreateDirectory(Path.Combine(root,"CreatorReports"));
                File.WriteAllText(Path.Combine(reports.FullName,$"{owner}-{Guid.NewGuid():N}.json"),
                    JsonSerializer.Serialize(new{Uid=owner,Snapshot=prior}));
                var target=NativeRepairPlan.Build(db,owner,view).Single();
                db.IndexPublished(session,owner,view);db.IndexRepairPlan(session,owner,view,[target]);
                var detail=new NativeCreator.EditInspection("EligibleForAttempt","edit_allowed",-2,true,true,true,true,true,
                    true,true,true,true,true,true,11);
                if(repost)detail=detail with{Decision="Unavailable",ReasonCode="edit_disabled",RepostCategory=27};
                Check(db.SaveHistoricalInspection(target,view,detail)&&db.HistoricalEvidence(target)?.Code==code&&
                    db.NativePosts(owner).Length==0&&db.NativeReviews(owner).Length==0,
                    "仅有平台历史和当次属主证据 · "+code);
                var raw=new LocalEpisodeFile("history",1,Path.Combine(root,"in.mp4"),100,DateTime.UtcNow);
                var local=new LocalQueueEntry(raw,100,1,73,name,Path.Combine(root,"out.mp4"),video.Title,"补档","简中");
                var render=new RenderEvidence(local.Output,new string('A',64),new string('B',64),new string('C',64),
                    new(1500,1280,720,true,"yuv420p")){Timeline=TimelineRecipe.Short};
                var item=new HistoricalEditSource(target,db.HistoricalEvidence(target)!,local,render).QueueItem(1);
                var plan=new NativeQueuePlan(null!,[],0,0,0,[]){
                    HistoricalEdits=repost?[]:[item],HistoricalReposts=repost?[item]:[]};
                typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,plan);
                Set(panel,"uid",owner);
                var observe=typeof(AutoQueuePanel).GetMethod("ObserveReceiptDetails",Flags)!;
                var show=typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!;
                var manual=typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!;
                CreatorQueueWorkflowSnapshot Project(CreatorDirectory current,bool parked=false,CreatorQueueItem? overrideItem=null){
                    Set(panel,"directory",current);
                    observe.Invoke(panel,[db,owner,db.NativeReviews(owner).ToDictionary(r=>r.Aid),null]);
                    var entry=overrideItem??item;
                    var pick=parked?new CreatorPick(null,"",0,[]){ParkedChoices=[entry]}:
                        new CreatorPick(entry,"补档",1,[]){Choices=[entry]};
                    show.Invoke(panel,[new CreatorQueueIndex([entry]),pick]);manual.Invoke(panel,[pick]);
                    panel.PublishWorkflowSnapshot();
                    return CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot);
                }
                var ready=Project(view);
                Check(ready.ExecutableCount==1&&ready.Items.Single() is {State:CreatorQueueWorkflowStates.Ready,
                    ExecutionSequence:1,ControlKey:not null}&&Read<DataGrid>(panel,"uploadRows").Items.Count==1,
                    "无本机前稿的有效历史候选进入最终排片 · "+code);
                Check(Project(view,true).Items.Single() is {State:CreatorQueueWorkflowStates.Parked,RemovedSequence:1,
                    ExecutionSequence:null},"历史手动稿暂放后不进入可执行顺序 · "+code);
                Check(Project(view,overrideItem:item with{Episode=2}).ExecutableCount==0&&
                    Project(view,overrideItem:item with{Historical=null,HistoricalRepost=null}).ExecutableCount==0,
                    "不能把历史证据移给其他集或冒充本机修订 · "+code);
                Check(Project(view with{Videos=[video with{State=0,Reason="已公开"}]}).ExecutableCount==0&&
                    Project(view with{Videos=[],Seasons=[group with{Members=[],Count=0}]}).ExecutableCount==0&&
                    Project(view with{Captured=view.Captured.AddHours(-1)}).ExecutableCount==0,
                    "原稿恢复公开、消失或目录过期使旧历史候选失效 · "+code);
                Check(Project(view).ExecutableCount==1&&db.SaveHistoricalInspection(target,view,
                    detail with{Decision="NeedsAttention",ReasonCode="publication_restricted"}),
                    "模拟候选显示后收到限制结果 · "+code);
                panel.PublishWorkflowSnapshot();
                Check(panel.WorkflowSnapshot.ExecutableCount==0&&panel.WorkflowSnapshot.Items.All(i=>
                    i.ExecutionSequence==null&&i.ControlKey==null)&&Read<DataGrid>(panel,"uploadRows").Items.Count==0&&
                    Project(view).ExecutableCount==0&&
                    db.NativePosts(owner).Length==0,"历史证据变化不能保留旧顺位或生成新回执 · "+code);
            }finally{panel.EndSession();Store.ClearPublished(session);RuntimePaths.TestDirectory=previous;}
        }
    }
}
