using System.IO;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void EditPhases(AutoQueuePanel panel,NativeReview review){
        foreach(var (phase,label) in new[]{("checking","核对编辑条件"),("transmitting","编辑传输中"),
            ("waitingCommit","编辑待提交"),("submitting","编辑提交中")}){
            panel.SetEditActivity(review,phase);
            var shot=CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot);
            var shown=Read<DataGrid>(panel,"planRows").Items.Cast<object>()
                .Single(x=>Cell<int>(x,"Episode")==review.Episode);
            var item=shot.Items.Single(r=>r.Episode==review.Episode);
            Check(item is {Active:true,ControlKey:null,ExecutionSequence:null,Review:false}&&
                item.Stage==label&&item.UploadState==phase&&Cell<string>(shown,"Stage")==label&&
                Cell<string>(shown,"Reason")==item.BlockingReason&&panel.EditObservation(review)?.State==phase&&
                shot.ExecutableCount==2&&shot.Items.Single(x=>x.Episode==11).ControlKey!=null,
                label+"与完整清单、MCP 一致，仅冻结当前稿件");
        }
        Check(panel.EditObservation(review with{Uid=review.Uid+1})==null&&
            panel.EditObservation(review with{Episode=review.Episode+1})==null&&
            panel.EditObservation(review with{Bvid="BV9999999999"})==null,
            "不同账号、集号或稿件不能冒领编辑状态");
        panel.EndEditActivity(review);
        Check(panel.EditObservation(review)==null,"结束编辑移除临时状态");
        var now=DateTimeOffset.UtcNow;
        var traffic=new NativeTrafficEdit(review.Uid,review.Aid,review.Bvid,review.Collection,review.Episode,
            new string('D',64),879,1510,4400,NativeTrafficEdit.Waiting,now.AddMinutes(-5),now);
        Check(panel.EditObservation(review with{Edit=traffic}) is {State:"awaitingReadback",Stage:"等待复查",Active:false}&&
            panel.EditObservation(review with{Edit=traffic with{Episode=1}})==null,
            "平台等待复查与编辑传输分开，其他集的历史不能覆盖本集");

        var workspace=new CreatorWorkspace();
        var queue=Read<AutoQueuePanel>(workspace,"queue");
        Set(queue,"uid",review.Uid);Set(workspace,"autoState","transferring");
        Set(workspace,"foregroundEdit",review);Set(workspace,"editTransferTitle",review.Title);
        queue.SetEditActivity(review,"transmitting");
        var stages=workspace.CaptureWorkflowRuntime().Stages;
        Check(stages.Single(s=>s.Stage=="upload").Active==false&&stages.Single(s=>s.Stage=="revision") is
            {State:"transmitting",Active:true},"前台原稿编辑只统计一笔媒体传输");
        var activeItem=panel.WorkflowSnapshot.Items.Single(i=>i.Episode==review.Episode);
        var prior=panel.WorkflowSnapshot with{Items=[activeItem],Groups=AutoQueuePanel.BuildWorkflowGroups([activeItem])};
        Set(queue,"workflowSnapshot",prior);
        queue.BeginRecheck();
        Check(queue.WorkflowSnapshot is {AccountSynchronized:false,ExecutableCount:0}&&
            queue.WorkflowSnapshot.Items.Single() is {State:"transmitting",Stage:"编辑传输中",Active:true,ControlKey:null},
            "目录刷新时只展示原稿编辑传输，不恢复旧目录操作权限");
        queue.SetEditActivity(review,"waitingCommit");
        Check(queue.WorkflowSnapshot.Items.Single() is {State:"editing",Stage:"编辑待提交",Active:true,ControlKey:null},
            "排片刷新中仍能区分编辑待提交");
        queue.EndEditActivity(review);
        Check(queue.WorkflowSnapshot.Items.All(i=>!i.Active)&&queue.WorkflowSnapshot.ExecutableCount==0,
            "编辑结束后不保留假进度");
        Set(workspace,"foregroundEdit",null!); Set(workspace,"editTransferTitle","");
        var restored=workspace.CaptureWorkflowRuntime().Stages;
        Check(restored.Single(s=>s.Stage=="upload") is {State:"transmitting",Active:true}&&
            restored.Single(s=>s.Stage=="revision").Active==false,"普通投稿不被编辑状态抑制");
        queue.EndSession();
    }
    static void SchedulePlan(){
        var home=Path.Combine(RuntimePaths.TestDirectory!,"schedule");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(home,"studio")).FullName;
        const long user=991;
        const int subject=334455;
        const string id="scheduletest",show="星港假期",collection="83001";
        using var db=new Store(RuntimePaths.Database);
        var root=new MediaFolders(Path.Combine(home,"原片"),Path.Combine(home,"成片"));
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),root);
        db.UpsertLibraryShow(id,show,show,[],collection);
        db.SaveBangumiCalendar([new(subject,show,show,3,2026)]);
        db.BindBangumi(id,subject);
        foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission(id,flag,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.SetSourceDownload("AniCh",true);
        var work=new AniChWatchWork(711,show,[1,2,3,4,5,6,7,8]);
        db.SaveAniChCatalog(db.BindAniChCatalog(id,1,work,()=>{}),work,[],()=>{});
        db.SaveProof(db.Shows().Single(),1,subject,[new(1,1,"2023-01-01"),new(6,6,"2099-03-06")],[]);
        db.StartDrill();
        var permit=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow,true);
        DirectoryVideo Video(int n,int state=0)=>new(n,"BV"+n.ToString("D10"),$"第{n}话『{show}』【简中字幕】",state,"");
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,
            [Video(1),Video(2),Video(3,-1),Video(4) with{Title=$"第4话『{show} 第二季』【简中字幕】"}],
            [new(83001,show,0,1,[1],true)],1);
        NativeQueuePlan Build(CreatorDirectory d)=>NativeLibraryQueue.Build(db,d,user,default);
        var plan=Build(directory);
        Check(plan.Schedule.Length==8&&plan.Snapshot.Queue.Items.Length==0&&db.NativePosts(user).Length==0,
            "真实订阅行保留在展示清单，绝不生成投稿项或回执");
        NativePlannedEpisode Row(int n)=>plan.Schedule.Single(x=>x.Episode==n);
        Check(Row(1) is {State:"completed",Stage:"已公开入集"}&&Row(2) is {State:"membership",Stage:"已公开待入集"}&&
            Row(3) is {State:"awaitingReceipt",Stage:"审核中"},"已公开、游离待入集、在审按真实状态分开");
        Check(Row(4).State=="waitingDownload"&&Row(5).State=="waitingDownload"&&permit.CoversPlan(Row(4)),
            "其他季同号不能占本季位置，缺原片的三开条目标为待下载");
        Check(plan.Schedule.Count(x=>x.Stage=="等待播出")==3,"明确未播及其后的未定日期不误报缺原片");
        Check(!permit.CoversPlan(Row(4) with{Subject=subject+1})&&!permit.CoversPlan(Row(4) with{ShowId="different"}),
            "同合集但 Bangumi 条目或番库身份变更不继承本次范围");
        Check(Build(directory with{Videos=[..directory.Videos,Video(5),Video(5) with{Aid=55,Bvid="BV0000000055"}]})
            .Schedule.Single(x=>x.Episode==5) is {Review:true,Stage:"同集多稿"},"真实同集多稿保留复核");
        Check(Build(directory with{Seasons=[directory.Seasons[0] with{Title=show+" 第二季"}]})
            .Schedule.All(x=>x is {State:"blocked",Stage:"合集待核"}),"合集季别不一致不判为公开或可下载");
        var index=plan.Snapshot.Queue;
        var panel=new AutoQueuePanel{ConfigurationLocked=true,Scope=permit};
        Set(panel,"uid",user);Set(panel,"directory",directory);
        CreatorQueueWorkflowSnapshot View(NativeQueuePlan value){
            typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.NativePlan),Flags)!.SetValue(panel,value);
            var pick=Pick(index.Items);
            Invoke(panel,"ShowFullPlan",index,pick);Invoke(panel,"ShowManualQueue",pick);
            panel.PublishWorkflowSnapshot();
            return CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot);
        }
        var visible=View(plan);
        Check(visible is {TotalCount:8,ExecutableCount:0,HeldCount:0,NeedsReviewCount:1,WaitingDownloadCount:2,MetadataWaitCount:3}
            &&visible.Items.All(x=>x is {ControlKey:null,ExecutionSequence:null,Enabled:false,Review:false}&&x.Stage!="notObserved"),
            "MCP 仅把待入集列为回查，不给占位行任何投稿序号或操作键");
        Check(visible.Items.Single(x=>x.Episode==1) is {State:"completed",UploadState:"done",HasReceipt:false}&&
            visible.Items.Single(x=>x.Episode==2) is {State:"membership",UploadState:"submitted",HasReceipt:false},
            "历史公开稿件不显示待投，不凭线上身份伪造本机回执");
        Check(Read<DataGrid>(panel,"planRows").Items.Count==8&&Read<DataGrid>(panel,"uploadRows").Items.Count==0,
            "完整清单与上传顺序分开，虚拟行不能进入顺序编辑");
        var mixed=View(plan with{Schedule=[Row(4) with{Subject=subject+1},Row(5) with{Stage="单集停投",State="blocked"},
            Row(6) with{Stage="整部停投",State="blocked"}]});
        Check(mixed.NeedsReviewCount==0&&mixed.HeldCount==3&&mixed.Items.Select(x=>x.Stage)
            .SequenceEqual(["本次范围外","单集停投","整部停投"]),"范围外和真实停投各有原因，不伪装成人工待核");
        var pending=new LocalQueueEntry(new(id,5,"local.mp4",100,DateTime.UtcNow),subject,1,83001,show,"out.mp4","第5话","新增","简中");
        var ready=View(plan with{Pending=[pending]});
        Check(ready.TotalCount==8&&ready.Items.Single(x=>x.Episode==5) is {State:"waitingRender",Stage:"已排片待出片",SourceFileName:"local.mp4",Active:false},
            "本机已排片优先于同集订阅，重复行合并");
        ScheduleSources(db,id,subject,directory,Build,View,panel);
        panel.EndSession();db.Stop();
        LegacySchedule(db);
    }

    static void LegacySchedule(Store db){
        const long uid=991;
        var window=new EpisodeWindow([],new DateOnly(2026,12,26));
        DirectoryVideo Video(int n,string title,int state=0,string reason="开放浏览")=>
            new(n,"BV"+n.ToString("D10"),title,state,reason);
        NativePlannedEpisode[] Observe(long collection,string title,string group,DirectoryVideo[] entries,
            string[]? aliases=null,DirectoryVideo[]? external=null,bool stop=false){
            string id="legacy"+collection;
            db.UpsertLibraryShow(id,title,title,aliases??[],collection.ToString());
            var owner=db.Shows().Single(x=>x.Id==id);
            var dir=new CreatorDirectory(DateTimeOffset.UtcNow,[..entries,..external??[]],
                [new(collection,group,0,entries.Length,entries.Select(e=>e.Aid).ToArray(),true)],1);
            var index=new NativeLibraryQueue.ScheduleIndex(dir,[]);
            var names=new NativeAlias.Names(title,NativeAlias.For(db,owner.Season,dir));
            NativeSeriesHold? pause=stop?new(uid,collection,id,1313,title,"三集终局",DateTimeOffset.UtcNow,3):null;
            return Enumerable.Range(1,13).Select(ep=>index.Observe(db,uid,owner,1313,1,collection,names,
                new(ep,"","","",true,false,false,false,false,true,""),window,13,pause,
                entries.Any(x=>ExistingOrder.Episode(x.Title)==ep))).ToArray();
        }
        var riders=Observe(9400103,"七叶树王国的七名骑士","全20集【七叶树王国的七名骑士】【简中字幕】周六更新",
            [Video(3,"【七叶树王国的七名骑士】 第3话 中文字幕")]);
        var mask=Observe(9400104,"朱色假面","全12集【朱色假面】【简中字幕】周六更新",
            [Video(2,"【朱色假面】 第2话 中文字幕")]);
        Check(riders[2].State=="completed"&&mask[1].State=="completed","仅将合集内带裸中文字幕尾标的精确旧题认作公开");
        var students=Observe(9400105,"学生会也有洞！","全12集【脑洞学生会】【简中字幕】周六更新",
            [Video(3,"『脑洞学生会！』第3话【中文字幕】")],["脑洞学生会"],stop:true);
        Check(students[2].State=="completed"&&students[0].Stage=="整部停投"&&students[0].Reason.Contains("缺集"),
            "停投保留历史公开稿，缺集同时展示整部停投和缺集");
        var saint=Observe(9400106,"黑化吧！圣女大人 第二季","全12集【黑化吧！圣女大人 第二季】【简中字幕】周四更新",
            [Video(4,"『黑化吧 圣女大人 第二季』第4话【中文字幕】"),Video(5,"『黑化吧 圣女大人 第一季』第5话【中文字幕】")]);
        Check(saint[3].State=="completed"&&saint[4].Review,"旧题感叹号差异不得跨季");
        const string force="至高之力";
        DirectoryVideo[] bilingual=[Video(1,"Vertex Force 至高之力 - 第一集"),Video(2,"Vertex Force 至高之力 - 第二集"),
            Video(3,"『至高之力 Vertex Force』第3话"),Video(4,"【至高之力】第4话【简中字幕】"),Video(5,"第5话『至高之力』【简中字幕】")];
        Check(Observe(9400107,force,force,bilingual).Take(5).All(x=>x.State=="completed")&&
            Observe(9400107,force,force,[bilingual[0],bilingual[3],bilingual[4]])[0].Review,
            "中英标题只有双向拼写和独立公开正片互证才归到本合集");
        const string magic="魔法★探险家",old="转生为成人游戏魔法探险家";
        DirectoryVideo[] changed=[Video(1,magic+" 第一集"),Video(2,old+" 第2话"),Video(3,old+" 第3话",-2,"审核退回"),
            Video(4,"【"+old+"】 第4话 【中文字幕】"),Video(5,"【"+old+"】 第5话 【中文字幕】"),
            Video(6,"第6话『"+old+"』【简中字幕】"),Video(10,"第10话『"+old+"』【简中字幕】",0,"稿件流量受到影响"),
            Video(11,"第11话『"+old+"』【简中字幕】"),Video(12,"第12话『"+old+"』【简中字幕】")];
        var fixedRows=Observe(9400108,magic,"全13集【"+old+"】【简中字幕】周六更新",changed);
        Check(fixedRows.Where(x=>x.State=="completed").Select(x=>x.Episode).SequenceEqual([1,2,4,5,6,11,12])&&
            fixedRows[2].Stage.Contains("退回")&&fixedRows[9].Stage.Contains("限流")&&
            fixedRows.Where(x=>x.State=="waitingDownload").Select(x=>x.Episode).SequenceEqual([7,8,9,13]),
            "旧合集多源证据区分公开、退回、限流、缺集");
        Check(Observe(9400108,magic,old,changed.Skip(1).ToArray()).All(x=>x.Review)&&
            Observe(9400108,magic,old+" 第二季",changed).All(x=>x.Review),
            "没有本名锚点或跨季不能仅凭相似名称归属");
        Check(Observe(9400108,magic,old,changed,external:[Video(7,old+" 第7话")])[6].Review&&
            Observe(9400108,magic,old,changed,external:[Video(81,old+" 第2话")])[1].Review,
            "游离历史别名与同集多稿都不能当作缺集或已入集");
        db.UpsertLibraryShow("otherlegacy",old,old,[],"999999");
        Check(Observe(9400108,magic,old,changed).All(x=>x.Review),"其他绑定也占用旧名时保留冲突");
    }
}
