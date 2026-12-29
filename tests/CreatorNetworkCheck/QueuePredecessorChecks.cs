using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // Exercise the two projections in the same order as Reload. The picker
    // can still carry a candidate selected just before the next account read.
    static void QueuePredecessorChecks(){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("前稿检查只允许使用隔离库");
        const long uid=3701,collection=84,aid=301;
        const int episode=8;
        using var db=new Store(RuntimePaths.Database);
        var claim=new NativePost(uid,collection,episode,"第8话【隔离作品】",new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim);
        var post=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",aid,"BV0000000301");
        var first=new NativeReview(uid,collection,episode,aid,post.Bvid,post.Title,0,false,NativeReview.First,
            "审核退回","episode-8.mp4",new string('B',64)){
            Input=new("source-8.mp4",1280,720,new string('C',64))};
        var locked=first with{Reason="锁定"};
        var repair=first with{Passed=true,Action=NativeReview.Repair};
        var restored=first with{Action=NativeReview.ReplacedAction,Attempt=-1,RestartAid=aid,
            BeforeRestart=first with{Action=NativeReview.Stop,Attempt=2,Output="",Digest="",Input=null},
            Split=EpisodeSplit.DefaultSeries with{PartTails=[new(1,AutoTailKind.Quick,true)]}};
        var removed=first with{Reason=NativeReview.ConfirmedRemoval};
        var video=new DirectoryVideo(aid,post.Bvid,post.Title,-2,first.Reason);
        var own=new DirectorySeason(collection,"隔离作品",0,1,[aid],true);
        var empty=own with{Count=0,Members=[]};
        var rejected=new CreatorDirectory(DateTimeOffset.UtcNow,[video],[own],1);
        var missing=rejected with{Videos=[],Seasons=[empty]};
        var panel=new AutoQueuePanel();
        Set(panel,"uid",uid);
        Set(panel,"workflowPosts",new[]{post});
        typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,new NativeQueuePlan(null!,[],0,0,0,[]));
        var save=typeof(Store).GetMethod("WriteReview",Flags)!;
        var observe=typeof(AutoQueuePanel).GetMethod("ObserveReceiptDetails",Flags)!;
        var show=typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!;
        var manual=typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!;
        CreatorQueueItem Candidate(NativeReview draft)=>new(900000001,collection.ToString(),"隔离作品",episode,
            draft.SubmittedTitle,draft.Output,"done","pending",false,false,false,false,null,true){Revision=draft};
        CreatorQueueWorkflowSnapshot Project(NativeReview draft,CreatorDirectory directory,
            NativeReview? current=null,bool parked=false){
            save.Invoke(db,[current??draft]);
            Set(panel,"directory",directory);
            var reviews=db.NativeReviews(uid).ToDictionary(r=>r.Aid);
            observe.Invoke(panel,[db,uid,reviews,null]);
            var item=Candidate(draft);
            var pick=parked?new CreatorPick(null,"",0,[]){ParkedChoices=[item]}:
                new CreatorPick(item,"",1,[]){Choices=[item]};
            show.Invoke(panel,[new CreatorQueueIndex([item]),pick]);
            manual.Invoke(panel,[pick]);
            panel.PublishWorkflowSnapshot();
            return CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot);
        }
        (int? Ready,int? Parked) GridSequences(){
            var row=Read<DataGrid>(panel,"planRows").Items.Cast<object>().Single();
            int? ReadNumber(string name)=>(int?)row.GetType().GetProperty(name)!.GetValue(row);
            return (ReadNumber("Sequence"),ReadNumber("RemovedSequence"));
        }
        foreach(var (label,draft,directory) in new[]{
            ("初次退回",first,rejected),
            ("普通锁定",locked,rejected with{Videos=[video with{State=-4,Reason=locked.Reason}]}),
            ("整集分 P 手动恢复",restored,rejected),
            ("曾公开后退回",repair,rejected),
            ("明确移除",removed,missing)}){
            var snapshot=Project(draft,directory);
            var row=snapshot.Items.Single();
            Check(snapshot.ExecutableCount==1&&snapshot.Groups.Single().ExecutableCount==1&&
                row.State==CreatorQueueWorkflowStates.Ready&&row.ExecutionSequence==1&&row.RemovedSequence==null&&
                !row.Active&&row.ControlKey!=null&&GridSequences()==(1,null),
                "前稿核验通过，完整计划和 MCP 均保留修订候选 · "+label);
        }
        var parked=Project(first,rejected,parked:true);
        Check(parked.ExecutableCount==0&&parked.RemovedCount==1&&
            parked.Items.Single() is {State:CreatorQueueWorkflowStates.Parked,ExecutionSequence:null,RemovedSequence:1,
                Active:false,ControlKey:not null}&&GridSequences()==(null,1),
            "合法前稿由用户暂放，保留暂放标志，不擅自恢复");
        void Reject(string label,CreatorDirectory directory,NativeReview? latest=null,
            NativeReview? draft=null,bool parked=false){
            var snapshot=Project(draft??first,directory,latest,parked);
            var row=snapshot.Items.Single();
            Check(row.State!=CreatorQueueWorkflowStates.Ready&&snapshot.ExecutableCount==0&&
                snapshot.Groups.Single().ExecutableCount==0&&row.ExecutionSequence==null&&row.ControlKey==null&&
                !row.Enabled&&!row.Active&&GridSequences().Ready==null,
                "新证据撤销旧修订序号与操作键 · "+label);
        }
        Reject("重新审核中",rejected with{Videos=[video with{State=-1,Reason=""}]});
        Reject("重新公开",rejected with{Videos=[video with{State=0,Reason=""}]});
        Reject("标题改变",rejected with{Videos=[video with{Title="更正后的标题"}]});
        Reject("BV 改变",rejected with{Videos=[video with{Bvid="BV0000000302"}]});
        Reject("同名异稿",rejected with{Videos=[video,video with{Aid=302,Bvid="BV0000000302"}]});
        Reject("目标合集受限",rejected with{Seasons=[own with{State=-4}]});
        Reject("稿件属于其他合集",rejected with{Seasons=[empty,own with{Id=85}]});
        Reject("目录未核全",rejected with{Seasons=[own with{Complete=false}]});
        Reject("尚未确认原稿移除",missing);
        Reject("确认移除后原稿重现",rejected,draft:removed);
        Reject("新目录权利投诉",rejected with{Videos=[video with{Reason="权利人投诉"}]});
        Reject("本机已更新为禁止投稿",rejected,first with{Reason="禁止投稿"});
        Reject("单集停投覆盖旧分 P 选择",missing,first with{Action=NativeReview.SexualHold,Reason="色情"},restored);
        Reject("恢复前原稿状态已变",missing,draft:restored);
        Reject("人工暂放期间出现权利限制",rejected with{Videos=[video with{Reason="权利人投诉"}]},parked:true);

        // While an old plan is being replaced, a claim and a new render may
        // already be live. Only the remaining ordinary row is still editable.
        var old=Candidate(first);
        var rendering=old with{Index=9,Episode=9,Title="第9话",File="episode-9.mp4",Revision=null};
        var free=rendering with{Index=10,Episode=10,Title="第10话",File="episode-10.mp4"};
        var alongside=new CreatorPick(old,"",3,[]){Choices=[old,rendering,free]};
        save.Invoke(db,[first]);
        Set(panel,"directory",rejected);
        observe.Invoke(panel,[db,uid,db.NativeReviews(uid).ToDictionary(r=>r.Aid),null]);
        show.Invoke(panel,[new CreatorQueueIndex(alongside.Choices),alongside]);
        manual.Invoke(panel,[alongside]);
        typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,old);
        panel.SetClaimedItem(old);
        var local=new LocalQueueEntry(new("test",9,"source-9.mp4",12,DateTime.UtcNow),11,1,collection,
            "隔离作品",rendering.File,rendering.Title,"新增","简中");
        panel.SetLocalActivity(local,CreatorQueueWorkflowStates.Rendering,"gpuRender");
        var parallel=CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot);
        var active=parallel.Items.Single(x=>x.Episode==episode);
        var encoding=parallel.Items.Single(x=>x.Episode==9);
        Check(active.Active&&active.ExecutionSequence==null&&active.ControlKey==null&&
            encoding is {Active:true,State:CreatorQueueWorkflowStates.Rendering,ExecutionSequence:null,ControlKey:null}&&
            parallel.ExecutableCount==1&&parallel.Groups.Single().ExecutableCount==1&&
            parallel.Items.Single(x=>x.Episode==10) is {Active:false,State:CreatorQueueWorkflowStates.Ready,
                ExecutionSequence:>0,ControlKey:not null},
            "已领取修订、后台出片与普通候选并行，只有未开始的集计入可执行");
        panel.ClearLocalActivity(local);
        panel.ReleaseClaimedItem(old);
        Check(panel.WorkflowSnapshot.Items.All(x=>!x.Active),"出片和领取释放后无残留活动标记");
        panel.EndSession();
    }
}
