using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static int passed;
    static T Read<T>(object target,string name)=>(T)target.GetType().GetField(name,Flags)!.GetValue(target)!;
    static void Set(object target,string name,object? value)=>target.GetType().GetField(name,Flags)!.SetValue(target,value);
    static object? Invoke(object target,string name,params object?[] args)=>target.GetType().GetMethod(name,Flags)!.Invoke(target,args);
    static T Cell<T>(object row,string name)=>(T)row.GetType().GetProperty(name)!.GetValue(row)!;
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++passed} {label}");
    }
    [STAThread] static int Main(string[] args){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-QueueAcceptance-").FullName;
        Console.WriteLine("ISOLATED "+RuntimePaths.TestDirectory);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try{
                if(args is [] or ["--preferences"])Preferences();
                if(args is [] or ["--selection"])Selection();
                if(args is [] or ["--plan"])FullPlan();
                if(args is [] or ["--live-order"])await LiveOrder();
                if(args is [] or ["--revision-order"])await RevisionOrder();
                if(args is [] or ["--schedule"])SchedulePlan();
                if(args is [] or ["--priority-controls"])await PriorityControls();
                if(args is [] or ["--plan-issues"])await PlanIssues();
                Console.WriteLine($"PASS queue acceptance {passed} assertions; no window, worker, network or account session started");
                app.Shutdown(0);
            }catch(Exception error){Console.Error.WriteLine(error);app.Shutdown(1);}
        };
        return app.Run();
    }
    static CreatorQueueItem Item(int episode,string render="done",bool review=false){
        var title=CreatorTitles.Suggest("701","隔离队列",episode,[],[]).Title;
        var path=Path.Combine(RuntimePaths.Data,title+".mp4");
        if(render=="done"&&!File.Exists(path)){
            using var file=File.Create(path);
            file.SetLength(1024*1024+1);
        }
        return new(episode,"701","隔离队列",episode,title,render=="done"?path:"",render,"pending",
            false,review,false,false,null,true,[]);
    }
    static CreatorPick Pick(CreatorQueueItem[] items,Store? db=null,PriorityMode mode=PriorityMode.Normal,bool ascending=false){
        var controls=db?.ManualUploadQueue(71)??[];
        return CreatorSelection.Pick(new(items),[],[],DateTimeOffset.UtcNow,ascending:ascending,
            manualOrder:controls.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position),
            removed:controls.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet(),priorityMode:mode);
    }
    static void Preferences(){
        var initial=new PostingPreferences();
        using(var db=new Store(RuntimePaths.Database)){
            Check(db.GetPostingPreferences()==initial&&initial.Priority==PriorityMode.Normal&&!initial.Ascending,
                "空白资料库默认常规顺序、同番最新集优先");
            foreach(var mode in new[]{PriorityMode.Gaps,PriorityMode.Repairs,PriorityMode.Normal}){
                var saved=initial with{Priority=mode};
                db.SetPostingPreferences(saved);
                using var reopened=new Store(RuntimePaths.Database);
                var panel=new AutoQueuePanel();
                Check(reopened.GetPostingPreferences()==saved&&panel.SelectedPreferences==saved,
                    mode+" 偏好持久化并恢复到独立排片控件");
                panel.EndSession();
            }
        }
    }
    static void Selection(){
        CreatorQueueItem[] items=[Item(2) with{CollectionEpisodes=[3]},Item(4),Item(5)];
        var normal=Pick(items);
        var missing=Pick(items,mode:PriorityMode.Gaps);
        var repair=Pick(items,mode:PriorityMode.Repairs);
        Check(normal.Choices.Select(x=>x.Episode).SequenceEqual([5,4,2]),"常规顺序同番先最新集再缺口");
        Check(missing.Choices.Select(x=>x.Episode).SequenceEqual([2,5,4]),"缺集优先可将中间缺口提前");
        Check(repair.Choices.Select(x=>x.Episode).SequenceEqual([5,4,2])&&
            repair.PriorityReasonsByIndex.Values.All(x=>x.StartsWith("补档优先")),
            "补档偏好没有补档候选时保持新增集顺序并给出准确依据");
        Check(Pick(items,ascending:true).Choices.Select(x=>x.Episode).SequenceEqual([4,5,2]),
            "同番升序只改变同优先级内的集序");
    }
    static void FullPlan(){
        var ready=Item(9);var waiting=Item(7,"pending");var overlapping=Item(4,"pending");
        var heldInIndex=Item(6,"pending",true);
        var index=new CreatorQueueIndex([ready,waiting,overlapping,heldInIndex]);
        var pick=Pick(index.Items);
        LocalQueueEntry Local(int episode)=>new(new("test-show",episode,Path.Combine(RuntimePaths.Data,$"raw-{episode}.mp4"),
            200,DateTime.UtcNow),100,1,701,"隔离队列",Path.Combine(RuntimePaths.Data,$"output-{episode}.mp4"),
            Item(episode).Title,"新增","简中");
        var local3=Local(3);var local4=Local(4);
        var snapshot=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,index,new([],[]));
        var plan=new NativeQueuePlan(snapshot,[local3,local4],4,0,2,[]){
            Holds=[new("701","test-show","隔离队列",5,"原片质量预检","缺少完整音轨","raw-5.mp4"),
                new("701","test-show","隔离队列",6,"季号核对","季号待确认","raw-6.mp4")],
            Notices=[new("701","test-show","隔离队列","等待元数据","本次剧集清单不完整")]
        };
        var panel=new AutoQueuePanel();
        typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.NativePlan),Flags)!.SetValue(panel,plan);
        Set(panel,"workflowPosts",new[]{new NativePost(71,701,2,Item(2).Title,"digest-2",2,"BV0000000002","等待排序",DateTimeOffset.UtcNow)});
        Invoke(panel,"ShowFullPlan",index,pick);Invoke(panel,"ShowManualQueue",pick);
        var rows=Read<DataGrid>(panel,"planRows").Items.Cast<object>().ToArray();
        Check(rows.Select(x=>Cell<int>(x,"Episode")).Order().SequenceEqual([0,2,3,4,5,6,7,9]),
            "完整计划同时显示未下载、待出片、暂缓、元数据等待和已有回执，重叠集号不重复");
        var local=rows.Single(x=>Cell<int>(x,"Episode")==3);
        Check(Cell<string>(local,"State")=="待出片"&&Cell<string>(local,"Source")=="raw-3.mp4"&&
            Cell<string>(local,"Reason").Contains("尚未就绪"),"待出片行显示原片与尚未就绪原因");
        var held=rows.Single(x=>Cell<int>(x,"Episode")==6);
        Check(Cell<string>(held,"Stage")=="季号核对"&&Cell<string>(held,"Reason")=="季号待确认",
            "已有索引的暂缓集保留逐项具体原因与阶段");
        Check(rows.Single(x=>Cell<int>(x,"Episode")==0) is {} metadata&&
            Cell<string>(metadata,"Reason")=="本次剧集清单不完整"&&
            Cell<string>(rows.Single(x=>Cell<int>(x,"Episode")==2),"Stage")=="等待排序",
            "元数据等待与入集排序记录不被当作可上传项目");
        Check(rows.Where(x=>Cell<int?>(x,"Sequence")!=null).Select(x=>Cell<int>(x,"Episode")).SequenceEqual([9]),
            "完整计划只给真正可执行项目分配投稿序号");
        panel.EndSession();
    }
    static async Task LiveOrder(){
        using var db=new Store(RuntimePaths.Database);
        var a=Item(9);var b=Item(8);var restored=Item(7);
        CreatorQueueItem[] items=[a,b,restored];
        db.SetManualUploadQueueItem(71,"701",7,true,2);
        var panel=new AutoQueuePanel{ConfigurationLocked=true};
        Set(panel,"uid",71);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        var pick=Pick(items,db);
        Invoke(panel,"ShowFullPlan",new CreatorQueueIndex(items),pick);Invoke(panel,"ShowManualQueue",pick);
        db.StartDrill();
        var parked=Read<DataGrid>(panel,"parkedRows");parked.SelectedItem=parked.Items[0];
        await (Task)Invoke(panel,"ChangeQueueState",true)!;
        int[] Visible()=>Read<DataGrid>(panel,"uploadRows").Items.Cast<object>().Select(x=>Cell<int>(x,"Episode")).ToArray();
        Check(Visible().SequenceEqual([9,8,7])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible()),
            "运行中首次恢复追加到末尾，界面与下一次实际领取顺序一致");
        var grid=Read<DataGrid>(panel,"uploadRows");grid.SelectedItem=grid.Items[2];
        await (Task)Invoke(panel,"ReorderSelected",-1)!;
        Check(Visible().SequenceEqual([9,7,8])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible()),
            "运行中上移未开始项目同时改变界面和下一次领取顺序");
        grid.SelectedItem=grid.Items[1];
        await (Task)Invoke(panel,"ChangeQueueState",false)!;
        Check(Visible().SequenceEqual([9,8])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible())&&
            Read<DataGrid>(panel,"parkedRows").Items.Count==1,"运行中移出项目后保留恢复入口并立即排除实际候选");
        var claim=new NativePost(71,701,9,a.Title,"digest-9",0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim);
        grid.SelectedItem=grid.Items[0];
        await (Task)Invoke(panel,"ChangeQueueState",false)!;
        Check(Visible().SequenceEqual([9,8])&&db.NativePosts(71).Single()==claim&&
            !db.ManualUploadQueue(71).Single(x=>x.Episode==9).Removed,"已领取项目不能移出，原生传输记录保持不变");
        db.Stop();panel.EndSession();
        using var reopened=new Store(RuntimePaths.Database);
        Check(Pick(items,reopened).Choices.Select(x=>x.Episode).SequenceEqual([9,8])&&
            reopened.ManualUploadQueue(71).Single(x=>x.Episode==7).Removed&&reopened.ManualUploadQueue(72).Length==0,
            "运行中保存的顺序及移出状态重开仍有效，其他账号隔离");
    }
    static async Task RevisionOrder(){
        const long user=99;
        const string show="隔离队列";
        using var db=new Store(RuntimePaths.Database);
        db.UpsertLibraryShow("revisionorder",show,show,[],"701");
        db.SaveBangumiCalendar([new(1001,show,show,1,2026)]);
        db.BindBangumi("revisionorder",1001);
        foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission("revisionorder",flag,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var permit=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow,true);
        var initial=new NativePost(user,701,10,Item(10).Title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(initial);
        var original=db.AdvancePost(initial,"已受理",110,"BV0000000110");
        var video=new DirectoryVideo(original.Aid,original.Bvid,original.Title,-2,"审核未通过");
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[video],[new(701,show,0,0,[],true)],1);
        db.ObserveReviews(user,directory);
        var output=Path.Combine(MediaLibraryPaths.PrepareFolder(NativeReviewMedia.OutputFolder(user)),"revision.mp4");
        File.WriteAllText(output,"fixture-only");
        db.SaveRevision(db.NativeReviews(user).Single(),new(output,new string('B',64),new MediaInfo(900,1920,1080,true,"yuv420p")){
            Source=Item(10).File,SourceWidth=1920,SourceHeight=1080},new string('D',64));
        var revisions=db.ManagedRevisions(user,permit,directory);
        Check(revisions is [{Revision.Action:NativeReview.First}],"退回原稿有唯一身份、成片和原片凭据时可调度修订");
        var revision=revisions.Single();
        CreatorQueueItem[] ordinary=[Item(11),Item(12)];
        (CreatorQueueIndex Index,CreatorPick Pick) Rebuild(){
            var controls=db.ManualUploadQueue(user);
            return Store.MergeRevisions(new(ordinary),Pick(ordinary),db.ManagedRevisions(user,permit,directory),PriorityMode.Normal,false,
                controls.ToDictionary(i=>i.Collection+"/"+i.Episode,i=>i.Position),
                controls.Where(i=>i.Removed).Select(i=>i.Collection+"/"+i.Episode).ToHashSet());
        }
        var (index,pick)=Rebuild();
        var panel=new AutoQueuePanel{ConfigurationLocked=true,Scope=permit};
        Set(panel,"uid",user);
        Set(panel,"directory",directory);
        Set(panel,"workflowPosts",db.NativePosts(user));
        // Match Reload: a stale picker alone is never sufficient to show a
        // revision. Re-read the actual fixture review against this directory.
        Invoke(panel,"ObserveReceiptDetails",db,user,db.NativeReviews(user).ToDictionary(r=>r.Aid),null);
        var raw=new LocalQueueEntry(new("second",1,"two.mp4",100,DateTime.UtcNow),2001,1,702,"第二部","out2.mp4","第1话","新增","简中");
        typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.NativePlan),Flags)!.SetValue(panel,
            new NativeQueuePlan(new(DateTimeOffset.UtcNow,index,new([],[])),[raw,raw with{Collection=703,Name="第三部"}],5,1,1,[]){
                Holds=[new("701","revisionorder",show,10,"本地原片核对","旧原片已有回执","raw.mp4")]});
        Invoke(panel,"ShowFullPlan",index,pick);
        Invoke(panel,"ShowManualQueue",pick);
        typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.Current),Flags)!.SetValue(panel,pick.Next);
        panel.PublishWorkflowSnapshot();
        CreatorQueueWorkflowItem View(int episode)=>CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot)
            .Items.Single(x=>x.Episode==episode);
        string Key(int n)=>CreatorQueueControlKey.For("701",n);
        Check(View(10) is {ControlKey:not null,ExecutionSequence:3}&&View(12).ControlKey!=null,
            "旧原片核对、原稿回执不覆盖修订的可执行序号，未领取的首项也能由 MCP 调整");
        var snapshot=panel.WorkflowSnapshot.Items;
        Check(snapshot.Count(x=>x.Episode==1)==2&&snapshot.DistinctBy(x=>x.Index).Count()==snapshot.Length&&
            snapshot.Where(x=>x.Episode==1).All(x=>x.Index is >=800_000_000 and <900_000_000),
            "不同合集的同集号与受管修订各有独立索引");
        var up=await panel.MoveQueueItemAsync(Key(10),Key(11),-1);
        var first=await panel.MoveQueueItemAsync(Key(10),Key(12),-1);
        Check(up.Ok&&first.Ok&&View(10).ExecutionSequence==1&&panel.Current?.Revision==revision.Revision&&
            Rebuild().Pick.Next?.Revision==revision.Revision,"将修订上移到首位会立即改变当前候选和重排后的下次领取");
        var claim=panel.Current!;
        panel.SetClaimedItem(claim);
        panel.ReleaseClaimedItem(claim with{});
        Check(View(10) is {Active:true,ControlKey:null}&&!(await panel.ChangeQueueItemStateAsync(Key(10),false)).Ok&&
            !(await panel.MoveQueueItemAsync(Key(12),Key(10),-1)).Ok,
            "原稿编辑开始后锁定该集，不能移出、交换或被其他请求解锁");
        Check((await panel.MoveQueueItemAsync(Key(11),Key(12),-1)).Ok&&ReferenceEquals(claim,panel.Current),
            "原稿编辑期间可交换其他候选，已领取的稿件不变");
        EditPhases(panel,revision.Revision!);
        panel.ReleaseClaimedItem(claim);
        Check((await panel.ChangeQueueItemStateAsync(Key(10),false)).Ok&&View(10) is {RemovedSequence:1,ControlKey:not null}&&
            Rebuild().Pick.ParkedChoices.Single().Revision==revision.Revision&&panel.Current?.Episode==11,
            "修订移出后回到可恢复名单，下一候选即时接续");
        Check((await panel.ChangeQueueItemStateAsync(Key(10),true)).Ok&&View(10).ExecutionSequence==3&&
            Rebuild().Pick.Choices.Last().Revision==revision.Revision,"恢复修订后进入实际执行队列末尾");
        var before=db.ManualUploadQueue(user);
        bool Refuses(Action change){
            try{change();return false;}
            catch(InvalidOperationException){return db.ManualUploadQueue(user).SequenceEqual(before);}
        }
        Check(Refuses(()=>db.ReorderManualUploadQueue(user,[("701",10),("701",11),("701",12)]))&&
            Refuses(()=>db.SetManualUploadQueueItem(user,"701",10,true,2))&&
            Refuses(()=>db.SaveManualUploadQueueState(user,[("701",11),("701",12)],"701",10,true)),
            "仅凭合集和集号不能更改有回执的项目");
        var stale=revision with{Revision=revision.Revision! with{Digest=new string('C',64)}};
        Check(Refuses(()=>db.SaveManualUploadQueueState(user,[("701",11),("701",12)],"701",10,true,stale,permit,directory)),
            "修订片指纹与当前有效凭据不同时拒绝使用旧对象");
        File.Delete(output);
        Check(!(await panel.ChangeQueueItemStateAsync(Key(10),false)).Ok&&db.ManualUploadQueue(user).SequenceEqual(before),
            "成片不再可用时拒绝按过期快照更改名单");
        File.WriteAllText(output,"fixture-only");
        var sent=db.BeginOriginalEdit(original,revision.Revision!,999);
        panel.PublishWorkflowSnapshot();
        Check(View(10) is {State:"awaitingReceipt",Stage:"编辑回执待核",Active:false,Review:false,ControlKey:null,ExecutionSequence:null},
            "原稿编辑待核即时撤回可执行序号与 MCP 编辑权限");
        Check(!(await panel.ChangeQueueItemStateAsync(Key(10),false)).Ok&&
            !(await panel.MoveQueueItemAsync(Key(12),Key(10),1)).Ok&&
            db.ManualUploadQueue(user).SequenceEqual(before)&&db.NativePosts(user).Single()==original,
            "编辑已经发送待核时，即使持有旧控制键也不能移动或移出，本地回执不变");
        var accepted=db.FinishOriginalEdit(sent,NativeEditOutcome.Submitted);
        panel.PublishWorkflowSnapshot();
        Check(View(10) is {State:"awaitingReceipt",Stage:"编辑已受理",Active:false,Review:false}&&
            panel.EditObservation(accepted) is {State:"awaitingReadback",Active:false},
            "已受理编辑等待独立回读，不能当成新稿传输或待人工核对");
        db.FinishOriginalEdit(accepted,NativeEditOutcome.Unavailable);
        db.AdvancePost(original,"提交待核");
        Check(!(await panel.ChangeQueueItemStateAsync(Key(10),false)).Ok&&db.ManualUploadQueue(user).SequenceEqual(before),
            "即使旧回执保留 AID，提交待核也不能按可执行修订改变顺序");
        db.Stop();panel.EndSession();
    }
}
