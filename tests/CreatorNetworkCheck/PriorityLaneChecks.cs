using System.IO;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void PriorityLaneChecks(NativeAutoSlot grant,CreatorQueueItem ordinary,CreatorQueueItem row,
        LocalQueueEntry local,LocalQueueEntry extension){
        var previous=grant.PriorityTurn;
        try{
            var focus=new UploadPriorityTarget("73",0,"splithold",503);
            var first=row with{Collection="73",Title="第12话",File="split-12.mp4"};
            var second=first with{Episode=11,Index=21,Title="第11话",File="split-11.mp4"};
            var normal=ordinary with{Index=44,Title="普通稿",File="other.mp4"};
            var order=new UploadPriorityOrder([focus]);
            var candidates=new[]{normal,first,second};
            var pick=new CreatorPick(normal,"普通优先",3,[]){Choices=candidates};
            var split=new AutoQueuePanel.SeriesQueue();
            var request=new SeriesPartRequest(99,73,Guid.NewGuid(),EpisodeSplit.DefaultSeries,first);
            var another=request with{Item=second};
            split.Add(request,false);
            split.Add(another,false);
            grant.PriorityTurn=UploadPriorityTurn.For(order,candidates,[]);
            var turn=grant.PriorityTurn;
            Check(turn.Active&&turn.Allows(first)&&turn.Allows(second)&&!turn.Allows(normal)&&
                AutoQueuePanel.ForegroundPick(split,split.Executable(pick),grant).Next==null,
                "整部优先的切片还没完成，不能让普通稿提前占用名额");
            var ready=new AutoQueuePanel.SeriesQueue();
            ready.Add(request,true);ready.Add(another,true);
            var head=AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),grant);
            Check(head.Next==first&&head.Choices.SequenceEqual([first,second])&&pick.Choices.SequenceEqual(candidates),
                "整部优先同时影响实际领取和候选顺序，原列表不变");
            EpisodePart[] parts=[new(1,"P1","a.mp4",new string('A',64),0,10),new(2,"P2","b.mp4",new string('B',64),10,10)];
            var staged=new NativeSeriesTransfer(request,parts,()=>{});
            Set(grant,"parallelSeries",staged);
            Check(!CreatorWorkspace.UseSecondSeriesLane(grant,first,staged)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,normal,staged)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,second with{File="A.MP4"},staged)&&
                CreatorWorkspace.UseSecondSeriesLane(grant,second,staged)&&
                AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),grant).Next==second,
                "不同集可并行，同集、共享文件、普通稿和已领取集不抢位置");
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],grant.CurrentPriorityClaims());
            Check(grant.PriorityTurn.Active&&!grant.PriorityTurn.Allows(normal),"最后一集在传输时优先仍有效");
            Set(grant,"parallelSeries",null);
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],grant.CurrentPriorityClaims());
            Check(grant.PriorityTurn.Active&&!grant.PriorityTurn.Allows(normal),
                "整部优先没有逐集完成证据时，传输结束不能释放普通排片");
            PriorityPreparationChecks(grant,normal,request,another,pick);
            grant.PriorityTurn=UploadPriorityTurn.For(new([focus with{ReadyOnly=true}]),[normal],grant.CurrentPriorityClaims());
            Check(!grant.PriorityTurn.Active&&grant.PriorityTurn.Allows(normal)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,second,staged),"显式仅优先可投时，本轮耗尽后接回普通排片");
            var single=order.Change("73",11,focus with{Episode=11});
            grant.PriorityTurn=UploadPriorityTurn.For(single,candidates,[]);
            Check(single.Rank(second)<single.Rank(first)&&AutoQueuePanel.ForegroundPick(ready,pick,grant).Next==second,
                "可从已优先的整部再抽一集排在它之前");
            var restored=single.Change("73",11,null);
            Check(restored.Rank(first)==restored.Rank(second)&&restored.Rank(normal)==int.MaxValue,
                "单独撤销该集不会消除整部优先");
            PriorityResumeChecks(grant,order,normal,another);
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],[(73,12)]);
            Check(grant.PriorityTurn.Active&&!grant.PriorityTurn.Allows(normal),"本轮已有原片待出片的目标继续优先");
            var plan=new NativeQueuePlan(null!,[local,extension],2,0,0,[]);
            grant.PriorityTurn=new(new([new("72",0,"longhold",502)]),0);
            Check(plan.Next(PriorityMode.Gaps,true,grant)==extension,"出片同样遵守优先番，保留其他通道");
            PriorityFailureChecks(normal,local,extension);
            PrioritySortingChecks(normal);
            PriorityLinkedChecks(normal);
            SeriesPriorityProofChecks(normal);
            PausedPreparationChecks();
        }finally{
            Set(grant,"parallelSeries",null);
            grant.PriorityTurn=previous;
        }
    }

    static void PrioritySortingChecks(CreatorQueueItem normal){
        var panel=new AutoQueuePanel();
        panel.ChoosePriority(PriorityMode.Repairs);
        var repair=new NativeReview(99,72,5,128,"BV0000000128","第五集",0,true,NativeReview.Repair,"复查");
        var revised=normal with{Index=900000012,Episode=5,Collection="72",Revision=repair};
        var gap=normal with{Index=45,Episode=7};
        var pick=new CreatorPick(normal,"原顺序",3,[]){
            Choices=[normal,gap,revised],KindsByIndex=new(){[normal.Index]="新增",[gap.Index]="缺口"},
            AutomaticPositions=new(){[normal.Index]=0,[gap.Index]=1}};
        Set(panel,"workflowPick",pick);
        Set(panel,"eligiblePredecessors",new Dictionary<long,NativeReview>{{repair.Aid,repair}});
        typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!.Invoke(panel,[pick]);
        var apply=typeof(AutoQueuePanel).GetMethod("ApplyQueueEdit",Flags)!;
        CreatorPick Reorder(params (string,int)[] pinned){
            apply.Invoke(panel,[pinned.ToHashSet()]);
            return Read<CreatorPick>(panel,"workflowPick");
        }
        Set(panel,"uploadOrder",new UploadPriorityOrder([new("71",0,"regular",501)]));
        Check(Reorder().Choices.SequenceEqual([normal,gap,revised]),"整部优先在同一组内仍按原排片策略排序");
        Set(panel,"uploadOrder",UploadPriorityOrder.Empty);
        var kept=Reorder((normal.Collection,normal.Episode));
        Check(kept.Choices.SequenceEqual([normal,revised,gap])&&kept.Next==revised&&kept.Eligible==2,
            "取消优先后保持已锁定位置，仅剩余候选按补档优先恢复，数量与可领取行一致");
        Check(Reorder().Choices.SequenceEqual([revised,normal,gap]),"补档不会因没有普通成片排序索引被放到常规新稿之后");
        Set(panel,"manualSnapshot",new ManualUploadQueueEntry[]{new(gap.Collection,gap.Episode,false,0)});
        Check(Reorder().Choices.SequenceEqual([gap,revised,normal]),"恢复顺序时手排继续生效");
    }

    static void PriorityResumeChecks(NativeAutoSlot permit,UploadPriorityOrder order,CreatorQueueItem normal,SeriesPartRequest eleven){
        var now=DateTimeOffset.UtcNow;
        var nine=eleven with{Item=eleven.Item with{Episode=9,Index=23,Title="第9话",File="split-9.mp4"}};
        var older=new SeriesContinuation("older",now.AddHours(-1),new string('A',64),null){Expires=now.AddMinutes(31)};
        var later=older with{Origin="later",Expires=now.AddMinutes(40)};
        var pick=new CreatorPick(eleven.Item,"原顺序",3,[]){Choices=[eleven.Item,nine.Item,normal]};
        var manual=new Dictionary<string,int>{{"73/11",0}};
        var single=order.Change("73",11,order.Targets[0] with{Episode=11});
        AutoQueuePanel.SeriesQueue Plan(UploadPriorityOrder priorities,bool ready,bool verified=true,
            Dictionary<string,int>? positions=null,CreatorPick? alternate=null,SeriesContinuation? earlier=null){
            var q=new AutoQueuePanel.SeriesQueue();
            q.Add(eleven,ready);q.Add(nine,ready);
            q.ScheduleResume(alternate??pick,positions??[],now,x=>x==nine?(earlier??older):later,
                (request,hint)=>hint.Due(now,[],request),(_,_)=>verified,priorities);
            return q;
        }
        permit.PriorityTurn=UploadPriorityTurn.For(order,pick.Choices,[]);
        var ready=Plan(order,true);
        var selected=AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),permit);
        var visible=ready.WithVisibleOrder(selected,pick.Choices);
        Check(!older.Due(now,[],nine)&&!later.Due(now,[],eleven)&&selected.Next==nine.Item&&
            selected.Basis.Contains("断点")&&visible.Choices.SequenceEqual([nine.Item,eleven.Item,normal])&&
            pick.Choices.SequenceEqual([eleven.Item,nine.Item,normal]),
            "整部优先无普通受理，已核验断点剩 31 分钟的第 9 话先于 40 分钟的第 11 话，保留原顺序");
        var panel=new AutoQueuePanel{Scope=permit};
        Set(panel,"seriesQueue",ready);
        Set(panel,"uploadOrder",order);
        typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,new NativeQueuePlan(null!,[],0,0,0,[]));
        typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!.Invoke(panel,[new CreatorQueueIndex(pick.Choices),visible]);
        typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!.Invoke(panel,[visible]);
        panel.PublishWorkflowSnapshot();
        var diagnostic=panel.WorkflowSnapshot.Items.Where(x=>x.ExecutionSequence.HasValue).OrderBy(x=>x.ExecutionSequence).ToArray();
        Check(diagnostic.Select(x=>x.Index).SequenceEqual([nine.Item.Index,eleven.Item.Index])&&
            diagnostic[0].ExecutionSequence==1&&diagnostic[1].ExecutionSequence==2&&diagnostic[0].PriorityReason.Contains("断点")&&
            panel.WorkflowSnapshot.Items.Any(x=>x.Index==normal.Index&&x.Stage==AutoQueuePanel.PriorityWaitStage),
            "分 P 实际领取、上传顺序和完整计划诊断一致，普通稿继续等待优先项目");
        var originalClaim=Read<CreatorQueueItem?>(permit,"claiming");
        try{
            Set(permit,"claiming",nine.Item);
            var available=AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),permit);
            Check(available.Next==eleven.Item&&available.Choices.SequenceEqual([eleven.Item])&&
                permit.IsClaiming(nine.Collection,nine.Item.Episode),
                "核验后第 9 话已在途，保留原领取并让空闲通道继续同部第 11 话");
        }finally{Set(permit,"claiming",originalClaim);}
        var pending=Plan(order,false);
        Check(pending.PrioritizeResume&&pending.PreparationOrder(pick).First()==nine&&
            pending.Executable(pick).Next==normal&&AutoQueuePanel.ForegroundPick(pending,pending.Executable(pick),permit).Next==null,
            "整部优先先核对较早到期的断点，未就绪前既不续传也不提前领取普通稿");
        var unfocused=Plan(UploadPriorityOrder.Empty,false);
        Check(!unfocused.PrioritizeResume&&unfocused.PreparationOrder(pick).First()==eleven&&
            Plan(UploadPriorityOrder.Empty,true).Executable(pick).Next==eleven.Item&&
            Plan(UploadPriorityOrder.Empty,true,earlier:older with{Expires=now.AddMinutes(30)}).Executable(pick).Next==nine.Item,
            "未开整部优先时仍须两次普通受理或剩余不超过 30 分钟才提位");
        foreach(var invalid in new[]{older with{Expires=now},older with{Claimed=now.AddSeconds(1)}})
            Check(Plan(order,true,earlier:invalid).Executable(pick).Next==eleven.Item&&
                Plan(order,false,earlier:invalid).PreparationOrder(pick).First()==eleven,
                invalid.Expires<=now?"整部优先不复用已过期凭据":"整部优先不复用尚未生效的凭据");
        Check(Plan(order,true,verified:false).Executable(pick).Next==eleven.Item&&
            Plan(order,true,positions:manual).Executable(pick).Next==eleven.Item&&
            Plan(order,false,positions:manual).PreparationOrder(pick).First()==eleven&&
            Plan(single,true).Executable(pick).Next==eleven.Item&&Plan(single,false).PreparationOrder(pick).First()==eleven,
            "过期前仍需完整凭据，不抢手排或明确指定的单集");
        var other=order.Change(normal.Collection,normal.Episode,new(normal.Collection,normal.Episode,"other",501));
        var different=pick with{Next=normal,Choices=[normal,eleven.Item,nine.Item]};
        Check(Plan(other,true,alternate:different).Executable(different).Next==normal&&
            !Plan(other,false,alternate:different).PrioritizeResume,"低优先断点不能让最高优先级普通稿让位");
        var yielding=new AutoQueuePanel.SeriesQueue();
        yielding.Add(eleven,true);yielding.Add(nine,false);
        yielding.ScheduleResume(pick,new Dictionary<string,int>(),now,x=>x==nine?older:null,(_,_)=>true,(_,_)=>false,order);
        Check(yielding.Waiting(eleven.Item)&&yielding.PrioritizeResume,"同级未借用普通缓存可计划让位给到期断点");
        permit.PriorityTurn=UploadPriorityTurn.For(single,pick.Choices,[]);
        yielding.ApplyResume(permit,pick);
        Check(!yielding.Waiting(eleven.Item)&&!yielding.PrioritizeResume,"让位前重新核对优先组，已改为单集优先的缓存不被占用");
    }

    static void PriorityFailureChecks(CreatorQueueItem normal,LocalQueueEntry local,LocalQueueEntry extension){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var permit=NativeAutoSlot.Arm(db,99,null,true,now,true);
        var order=new UploadPriorityOrder([new("72",0,"longhold",502)]);
        var plan=new NativeQueuePlan(null!,[local,extension],2,0,0,[]);
        var panel=new AutoQueuePanel{Scope=permit};
        UploadPriorityTurn Turn()=>panel.BuildTurn(permit,order,[normal],plan,[]);
        permit.PriorityTurn=Turn();
        var queued=new CreatorQueueWorkflowItem(normal.Index,normal.Show,normal.Episode,normal.Collection,
            normal.Title,CreatorQueueWorkflowStates.Ready,"ready",1,null,"","","","","done","pending",true,false,false,false);
        var waiting=AutoQueuePanel.ProjectPriorityWait(queued,permit.PriorityTurn);
        Check(permit.PriorityTurn.Active&&!permit.PriorityTurn.Allows(normal)&&waiting.ExecutionSequence==null&&
            waiting.Stage==AutoQueuePanel.PriorityWaitStage&&waiting.BlockingReason.Length>0&&
            AutoQueuePanel.BuildWorkflowGroups([waiting]).Single().ExecutableCount==0,
            "优先项出片期间普通稿保留在原列表，不再显示为此轮可领取");
        var parked=queued with{State=CreatorQueueWorkflowStates.Parked,ExecutionSequence=null,RemovedSequence=1};
        var transferring=queued with{State=CreatorQueueWorkflowStates.Transmitting,Active=true,ExecutionSequence=null};
        Check(AutoQueuePanel.ProjectPriorityWait(parked,permit.PriorityTurn)==parked&&
            AutoQueuePanel.ProjectPriorityWait(transferring,permit.PriorityTurn)==transferring&&
            AutoQueuePanel.ProjectPriorityWait(queued,UploadPriorityTurn.None)==queued,
            "优先等待不改已移出和在途项目，撤销后恢复原顺序");
        var issue=new InvalidDataException("缺少第一档拼接素材");
        Check(!permit.DeferPriorityPreparation(local,issue,now)&&
            !permit.DeferPriorityPreparation(extension,new OperationCanceledException(),now)&&
            permit.DeferPriorityPreparation(extension,issue,now)&&
            !permit.DeferPriorityPreparation(extension,issue,now.AddSeconds(20)),
            "仅暂缓实际失败的优先出片任务，重复回调不延长等待");
        Check(Turn().Active&&!Turn().Allows(normal)&&plan.Next(PriorityMode.Normal,true,permit)==local&&
            permit.LocalInputReady(extension,now)&&permit.EpisodeReady("72",extension.Raw.Episode,now)&&
            permit.PriorityPreparationReady(extension,now.AddMinutes(2))&&
            permit.PriorityPreparationReady(extension with{Raw=extension.Raw with{Bytes=extension.Raw.Bytes+1}},now),
            "片尾失效时其他准备能接续，整部仍保留优先，不记为原片异常，到期或替换素材即复核");
        Check(!panel.BuildTurn(permit,new([order.Targets[0] with{ReadyOnly=true}]),[normal],plan,[]).Active,
            "仅优先可投时，片尾待处理不阻塞普通稿");
        var review=new NativeReview(99,72,12,123,"BV0000000123","测试",0,true,NativeReview.Repair,"退回");
        Check(CreatorWorkspace.PreferLocalRender(order,PriorityMode.Normal,local with{Kind="新增"},review,false)==false&&
            CreatorWorkspace.PreferLocalRender(order,PriorityMode.Repairs,extension,review with{Collection=71},false)&&
            CreatorWorkspace.PreferLocalRender(UploadPriorityOrder.Empty,PriorityMode.Normal,local with{Kind="新增"},review,false),
            "同一出片通道先比较指定优先项，无指定时仍按原方案比较新增与补档");
        permit.Cancel();
    }

    static void PriorityLinkedChecks(CreatorQueueItem normal){
        var prior=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅允许在隔离目录运行");
        var root=Directory.CreateDirectory(Path.Combine(prior,"优先关联投稿")).FullName;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"资料")).FullName;
        try{
            const long uid=99,aid=33;
            const string title="第2话【光影实验室】【简中字幕】",show="光影实验室";
            using var db=new Store(RuntimePaths.Database);
            db.UpsertLibraryShow("linked",show,show,[],"72");
            db.SaveBangumiCalendar([new(502,show,show,3,2026)]);
            db.BindBangumi("linked",502);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission("linked",permission,true);
            MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(Path.Combine(root,"原片"),Path.Combine(root,"成片")));
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
            var target=new UploadPriorityOrder([new("72",2,"linked",502)]);
            grant.PriorityTurn=new(target,int.MaxValue);
            var video=new DirectoryVideo(aid,"BV0000000033",title,0,"稿件流量受影响 · 稿件中发现问题。");
            var post=new NativePost(uid,72,2,title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post);
            db.AdvancePost(db.AdvancePost(post,"已受理",aid,video.Bvid),"已公开入集并核序");
            CreatorDirectory ReadDirectory()=>new(DateTimeOffset.UtcNow,[video],[new(72,show,0,1,[aid],true)],1);
            var before=ReadDirectory();
            db.ObserveReviews(uid,before);
            NativeReview Render(NativeReview row,string name,char digest){
                var output=Path.Combine(MediaLibraryPaths.PrepareFolder(NativeReviewMedia.OutputFolder(uid)),name+".mp4");
                File.WriteAllText(output,"synthetic "+name);
                db.SaveRevision(row,new(output,new string(digest,64),new MediaInfo(5090,1920,1080,true,"yuv420p")){
                    Source=Path.Combine(root,"原片","示例.mp4"),SourceWidth=1920,SourceHeight=1080},new string('D',64));
                return db.NativeReviews(uid).Single();
            }
            NativeReview[] Plan(CreatorDirectory view,params long[] deferred)=>
                CreatorWorkspace.PlannedTrafficEdits(db,uid,view,grant,deferred.ToHashSet());
            var first=Render(db.NativeReviews(uid).Single(),"first",'B');
            var detail=new NativeArchiveReadback(uid,aid,video.Bvid,title,0,"开放浏览","",1,2000,1199,27,1,null,false){OwnerConfirmed=true};
            var pending=db.ReserveTrafficEdit(first,detail,5090,before,grant);
            Check(Plan(before).Length==0,"原稿编辑结果待核时不能靠优先设置重新领取");
            var linked=Render(db.RecordTrafficOutcome(pending,NativeEditOutcome.Unavailable),"second",'C');
            var current=ReadDirectory();
            var candidates=Plan(current);
            var panel=new AutoQueuePanel{Scope=grant};
            Set(panel,"uid",uid);
            foreach(var phase in new[]{"checking","transmitting","waitingCommit","submitting"}){
                panel.SetEditActivity(first,phase);
                Check(panel.BuildTurn(grant,target,[normal],null,[]).Active,
                    $"在途优先编辑 {phase} 保留当前轮次，不给普通稿提前占位");
            }
            panel.EndEditActivity(first);
            Check(!panel.BuildTurn(grant,target,[normal],null,[]).Active,"已结束的原稿编辑不再占用优先轮次");
            grant.PriorityTurn=panel.BuildTurn(grant,target,[normal],null,candidates);
            Check(candidates.SequenceEqual([linked])&&linked.CanSubmitLinked&&!CreatorWorkspace.CanStageTrafficEdit(linked)&&
                !grant.PriorityTurn.Allows(normal)&&grant.PriorityTurn.Allows(linked.Collection,linked.Episode),
                "已核实的优先二档关联投稿能排到普通稿前，仍不能走原稿并行编辑通道");
            Check(Plan(before with{Captured=linked.Edit!.Checked!.Value.AddTicks(-1)}).Length==0&&
                Plan(current,aid).Length==0&&Plan(current with{Videos=[video with{Bvid="BV0000000355"}]}).Length==0,
                "旧目录、延后复核和身份变化都不能占用优先名额");
            grant.HoldEpisode("72",2,DateTimeOffset.UtcNow.AddMinutes(2));
            Check(Plan(current).Length==0&&!panel.BuildTurn(grant,target,[normal],null,candidates).Active&&
                db.NativePosts(uid).Single().Aid==aid,"单集冷却即使遇到上一次排片也应让位，原稿回执不变");
            PriorityPreuploadChecks(db,grant,panel,new([new("72",0,"linked",502)]),current,normal);
            grant.Cancel();
        }finally{RuntimePaths.TestDirectory=prior;}
    }

    static void PriorityPreuploadChecks(Store db,NativeAutoSlot grant,AutoQueuePanel panel,UploadPriorityOrder order,
        CreatorDirectory view,CreatorQueueItem normal){
        NativePost Claim(int episode,string stage,bool refused){
            var original=new NativePost(99,72,episode,$"第{episode}话『光影实验室』【简中字幕】",
                episode.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(original);
            var saved=db.AdvancePost(original,stage);
            if(refused)db.RememberPartRefusal(original,1,1,null);
            return saved;
        }
        var held=Claim(3,"未提交，待复核",true);
        Claim(4,"提交待核",true);
        var interrupted=Claim(5,"未提交，待复核",false);
        var current=view with{Captured=DateTimeOffset.UtcNow};
        var due=db.ReceiptPartRefusalUntil(held)??throw new Exception("测试缺少明确拒绝记录");
        var posts=db.NativePosts(99);
        var unbound=new CreatorQueueItem(3,"72","光影实验室",3,held.Title,"3.mp4","done","pending",false,false,false,false,null,true);
        var reserved=unbound with{Fresh=new(RuntimePaths.Database,"linked",502,1,3,3,held.Sha256,unbound,"简中")};
        Set(grant,"claiming",reserved);
        Check(grant.TryDeferReserved(db,99,reserved,held.Updated.AddSeconds(2))&&
            !grant.EpisodeReady("72",3,due.AddTicks(-1))&&grant.EpisodeReady("72",3,due),
            "异步回调晚到不能重复加十分钟，仍按已核实的本次拒绝时间复查");
        Set(grant,"claiming",reserved);
        Check(grant.TryDeferReserved(db,99,reserved,due.AddSeconds(1))&&grant.EpisodeReady("72",3,due.AddSeconds(1))&&
            db.NativePosts(99).Contains(held),"普通稿回调迟于本次 406 截止时间不重启十分钟，未核实占位仍保留");
        var refusedError=new NativeTransferException(NativeTransferFailure.PreuploadNotConfirmed,406);
        Check(CreatorWorkspace.DeferSeriesTransfer(db,grant,reserved,held,refusedError,due.AddSeconds(-1))==due&&
            !grant.EpisodeReady("72",3,due.AddTicks(-1))&&grant.EpisodeReady("72",3,due)&&
            CreatorWorkspace.DeferSeriesTransfer(db,grant,reserved,held,refusedError,due)==due&&
            grant.EpisodeReady("72",3,due)&&db.NativePosts(99).Contains(held),
            "并行分 P 回调临近或恰逢本次 406 截止，不再叠加两分钟，仍需完整目录核销");
        var peer=normal with{Collection="72",Episode=6};
        UploadPriorityTurn Select(UploadPriorityOrder priorities,CreatorDirectory snapshot){
            Set(panel,"workflowPosts",posts);
            Set(panel,"directory",snapshot);
            Set(panel,"uploadOrder",priorities);
            panel.RefreshPriorityRechecks(db,grant,priorities);
            return grant.PriorityTurn=panel.BuildTurn(grant,priorities,[normal],null,[]);
        }
        var group=Select(order,current);
        Check(group.Active&&group.Allows(peer)&&!group.Allows(normal)&&panel.PriorityRecheckAt==due&&
            db.NativePosts(99).SequenceEqual(posts),
            "明确的 406 未提交在复核前保留整部优先，同部其他集仍可调度，未改写占位");
        var single=order.Change("72",0,null).Change("72",3,order.Targets[0] with{Episode=3});
        var turn=Select(single,current);
        Check(turn.Active&&!turn.Allows(peer)&&!turn.Allows(normal)&&panel.PriorityRecheckAt==due,
            "仅优先第 3 话时保留本集，低优先同部和普通稿都不抢占");
        Check(!Select(UploadPriorityOrder.Empty,current).Active&&panel.PriorityRecheckAt==null&&
            !Select(new([order.Targets[0] with{Episode=4}]),current).Active&&
            !Select(new([order.Targets[0] with{Episode=5}]),current).Active,
            "撤销优先立即让位，提交待核或缺少这次 406 证据不能占住普通稿");
        var duplicate=current with{Videos=[..current.Videos,new(34,"BV0000000034",held.Title,-2,"退回")]};
        bool ProtectedWithoutRefusal(CreatorDirectory view)=>!Select(order,view).Allows(normal)&&panel.PriorityRecheckAt==null&&
            !Select(single,view).Active&&panel.PriorityRecheckAt==null;
        Check(ProtectedWithoutRefusal(duplicate)&&ProtectedWithoutRefusal(current with{Pages=2})&&
            ProtectedWithoutRefusal(current with{Seasons=[current.Seasons.Single() with{Title="别的作品"}]}),
            "线上出现同集、缺页和合集错绑均不保留 406 等待，整部优先仍独立等待完整核对，单集优先不扩权");
        Set(panel,"manualSnapshot",new ManualUploadQueueEntry[]{new("72",3,true,0)});
        Check(ProtectedWithoutRefusal(current),"人工移出的 406 稿不占等待位，整部其他待核项仍受保护");
        Set(panel,"manualSnapshot",Array.Empty<ManualUploadQueueEntry>());
        Check(Select(order,current).Active,"恢复后按原稿件身份重新核对等待");
        var item=unbound with{Index=5,Episode=5,Title=interrupted.Title,File="5.mp4"};
        var interruptedItem=item with{Fresh=new(RuntimePaths.Database,"linked",502,1,5,5,interrupted.Sha256,item,"简中")};
        var now=DateTimeOffset.UtcNow;
        var failure=new PreSubmitInterruption(99,72,502,5,interrupted.Sha256,interrupted,
            new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,500,part:4));
        Set(grant,"claiming",interruptedItem);
        grant.DeferTransfer(db,99,interruptedItem,failure,now);
        var fifth=new UploadPriorityOrder([order.Targets[0] with{Episode=5}]);
        Check(CreatorWorkspace.HoldInterruptedMedia(grant,interruptedItem,failure,now)&&
            Select(fifth,current).Active&&!grant.PriorityTurn.Allows(normal)&&
            panel.PriorityRecheckAt==null&&panel.PriorityLocalRetryAt==now.AddMinutes(5)&&
            !AutoQueuePanel.PriorityWaitReason(panel.PriorityRecheckAt,panel.PriorityLocalRetryAt).Contains("406"),
            "前台明确 PUT 500 中断按本集原 5 分钟计时保位，不误报为 406 或额外定时刷新整目录");
        Check(Select(order,current).Active&&panel.PriorityLocalRetryAt==now.AddMinutes(5)&&panel.PriorityRecheckAt==due&&
            !Select(UploadPriorityOrder.Empty,current).Active&&panel.PriorityLocalRetryAt==null&&panel.PriorityRecheckAt==null&&
            db.NativePosts(99).SequenceEqual(posts),"同部临时等待和 406 独立计时，取消优先立即复原，所有回执原样保留");
        var expiry=now.AddMinutes(5);
        var pending=grant.InterruptedTransfers(99,expiry.AddTicks(-1)).Single();
        var cleared=pending with{Cleared=now.AddSeconds(1)};
        var behind=UploadPriorityTurn.For(new([order.Targets[0] with{ReadyOnly=true}]),[normal],[]);
        Check(!AutoQueuePanel.RetryCrossedDuringPick([cleared],behind,[],expiry.AddTicks(-1))&&
            AutoQueuePanel.RetryCrossedDuringPick([cleared],behind,[],expiry)&&
            AutoQueuePanel.RetryCrossedDuringPick([cleared],new(fifth,int.MaxValue),[],expiry.AddSeconds(1))&&
            !AutoQueuePanel.RetryCrossedDuringPick(grant.InterruptedTransfers(99,expiry),behind,[],expiry),
            "已核销优先传输在筛选后到期，整部或单集优先均只需一次重排，避免普通稿抢先");
        Check(!AutoQueuePanel.RetryCrossedDuringPick([pending],behind,[],expiry)&&
            !AutoQueuePanel.RetryCrossedDuringPick([cleared],UploadPriorityTurn.None,[],expiry)&&
            !AutoQueuePanel.RetryCrossedDuringPick([cleared],behind,[new("72",5,true,0)],expiry)&&
            !AutoQueuePanel.RetryCrossedDuringPick([cleared],new(order,0),[],expiry)&&
            !AutoQueuePanel.RetryCrossedDuringPick([cleared],new(single,int.MaxValue),[],expiry),
            "未核销、撤销优先、人工移出、同级已就绪或只优先别集均不触发重排");
        db.SetPermission("linked","upload",false);
        Check(!Select(order,current).Allows(normal)&&panel.PriorityRecheckAt==null&&panel.PriorityLocalRetryAt==null&&
            db.NativePosts(99).SequenceEqual(posts),
            "用户关闭投稿之后旧许可不再保留 406 等待，不碰待核回执，不视为整部已完成");
    }
}
