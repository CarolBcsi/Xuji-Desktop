using System.IO;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void PriorityPreparationChecks(NativeAutoSlot grant,CreatorQueueItem other,SeriesPartRequest first,
        SeriesPartRequest second,CreatorPick all){
        var queue=new AutoQueuePanel{Scope=grant};
        var series=new AutoQueuePanel.SeriesQueue();
        var ordinary=first with{Collection=long.Parse(other.Collection),Item=other,Token=Guid.NewGuid()};
        series.Add(ordinary,false);
        var only=all with{Next=other,Choices=[other],Eligible=1};
        Set(queue,"seriesQueue",series);
        Set(queue,"workflowPick",only);
        Check(queue.PreferPriorityRender&&queue.PendingSeries.SequenceEqual([ordinary])&&
            queue.MayPrepareSeries(grant,other)&&!grant.PriorityTurn.Allows(other)&&
            AutoQueuePanel.ForegroundPick(series,only,grant).Next==null,
            "优先整部等待审核时，先核对优先修订和缺口，剩余分 P 槽能预制其他作品但不能上传");
        series.Add(first,false);
        series.Add(second,false);
        Set(queue,"workflowPick",all);
        Check(!queue.PreferPriorityRender&&queue.PendingSeries.SequenceEqual([first,second])&&
            !queue.MayPrepareSeries(grant,other)&&queue.MayPrepareSeries(grant,first.Item)&&
            AutoQueuePanel.SeriesQueue.PreparationGroup([ordinary,first,second],grant.PriorityTurn).SequenceEqual([first,second]),
            "优先作品能分 P 时收回空闲预制槽，次要作品不抢占本番出片且不改原排片");
        var explicitEpisode=new UploadPriorityOrder([new(first.Item.Collection,first.Item.Episode,"splithold",503)]);
        Check(AutoQueuePanel.SeriesQueue.PreparationGroup([ordinary],new(explicitEpisode,0)).Length==0&&
            AutoQueuePanel.SeriesQueue.PreparationGroup([ordinary],UploadPriorityTurn.None).SequenceEqual([ordinary]),
            "独立单集优先和取消优先的预制顺序保持原样");
    }

    static void PausedPreparationChecks(){
        var original=RuntimePaths.TestDirectory??throw new InvalidOperationException("只允许隔离测试");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(original,"暂停时本机任务")).FullName;
        const long uid=496;
        const string title="玻璃房",show="localrender",key="661";
        const int subject=7031;
        try{
            using var db=new Store(RuntimePaths.Database);
            db.UpsertLibraryShow(show,title,title,[],key);
            db.SaveBangumiCalendar([new(subject,title,title,1,2026)]);
            db.BindBangumi(show,subject);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var category=new NativeCategory(1,"动画","动画");
            var permit=NativeAutoSlot.Arm(db,uid,category,true,DateTimeOffset.UtcNow,true);
            var row=new CreatorQueueItem(71,key,title,9,"第9话『玻璃房』【简中字幕】","cut.mp4",
                "done","pending",false,false,false,false,null,true);
            var proof=new CreatorFreshProof(RuntimePaths.Database,show,subject,1,1,2,new string('F',64),row,"简中");
            var ready=row with{Fresh=proof};
            var snapshot=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,new([ready]),new([],[]));
            db.SetScopePaused("upload","",true);
            var scope=NativePreparation.For(db,uid,permit);
            Check(scope!=null&&scope.Includes(proof)&&snapshot.ApplyForPreparation(db,scope).Queue.Items.Single().Enabled&&
                !snapshot.ApplyLibrary(db).Queue.Items.Single().Enabled&&
                NativePreparation.For(db,uid+1,permit)==null&&NativePreparation.For(db,uid,null)==null,
                "暂停投稿只保留现有账号自身的只读排片，手动投稿、未授权和其他账号均不可沿用");
            var old=snapshot with{Queue=new([row,ready with{Fresh=proof with{Subject=subject+1}}])};
            Check(old.ApplyForPreparation(db,scope).Queue.Items.All(x=>!x.Enabled),
                "只读排片不提升无凭据历史行，也不接受串番的收件凭据");
            try{permit.Take(db,uid,ready,category,DateTimeOffset.UtcNow);throw new Exception("暂停仍然领单");}
            catch(InvalidDataException){}
            Check(!permit.IsClaiming(661,9)&&!permit.SameScope(db,uid,DateTimeOffset.UtcNow)&&
                permit.SameWorkflow(db,uid,DateTimeOffset.UtcNow),"准备范围不能作为新投稿授权");
            db.SetScopePaused("preparation","",true);
            Check(NativePreparation.For(db,uid,permit)==null&&!snapshot.ApplyForPreparation(db,scope).Queue.Items.Single().Enabled,
                "暂停准备后旧排片凭据也不能放行");
            db.SetScopePaused("preparation","",false);
            db.SetScopePaused("upload","",false);
            Check(permit.SameScope(db,uid,DateTimeOffset.UtcNow)&&snapshot.ApplyLibrary(db).Queue.Items.Single().Enabled,
                "恢复投稿后仍以同一授权、新读取的名单为准");
            db.SetScopePaused("show",show,true);
            Check(NativePreparation.For(db,uid,permit)==null,"明确单番暂停仍然停止该番");
            permit.Cancel();
        }finally{
            RuntimePaths.TestDirectory=original;
        }
    }
}
