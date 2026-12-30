using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SeriesSourceChecks {
    internal static async Task Run(Store db,string quick,string raw,string output,string ff,
        Action<bool,string> check,CancellationToken ct){
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅限隔离库");
        const long uid=927;
        const string generic="退回仅自见 · 稿件中发现问题。";
        using var scanner=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离测试",100000,[],TimeSpan.Zero){Caption="简中"}));
        async Task Source(string tint){
            Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
            // Motion makes even equal-length cuts have distinct media hashes.
            await MediaEngine.Run(ff,["-nostdin","-v","error","-xerror","-n","-f","lavfi","-i",
                $"testsrc2=size=1920x1080:rate=24,drawbox=x=0:y=0:w=160:h=160:color={tint}:t=fill",
                "-f","lavfi","-i","sine=frequency=410:sample_rate=48000","-t","58",
                ..NvencPipeline.Encode(20,RenderSpeed.Fast),"-c:a","aac","-b:a","192k","-ac","2",raw],ct);
        }
        async Task Refuse(Func<Task> action,string label){
            try{await action();}
            catch(InvalidDataException){check(true,label);return;}
            throw new Exception("误放行 "+label);
        }
        var settings=AutoTailSettings.Read();
        await AutoTailSettings.SaveAsync(settings,settings with{Quick=[quick]},ct);
        await Source("cyan");
        string oldHash=MediaEngine.Hash(raw);
        await LocalEpisodeRender.PrepareAsync(raw,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",
            title="星港",output=raw,playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
        var start=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
            [new(72,"星港",0,2,[1,3],true)],1);
        var single=new EpisodeSplit(0,AutoTailKind.Quick){NoTail=true,Seconds=5};
        var series=single with{Seconds=6};
        db.SetSeriesSplit(uid,"90312",100,72,start,single);
        var item=NativeLibraryQueue.Build(db,start,uid,ct).Snapshot.Queue.Items.Single();
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var first=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        var parts=await NativePartRender.RenderFreshAsync(RuntimePaths.Database,uid,item,single,null,ct,ct.ThrowIfCancellationRequested);
        check(parts.Length==12&&parts.All(p=>Math.Abs(p.Duration-p.EncodedSeconds)<.15),"初次整部方案为单集 12 P 无尾");
        first.Take(db,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);
        var upload=first.BindSeriesParts(db,uid,item,single,parts) with{ContinuousReview=(first,[])};
        var claim=new NativePost(uid,72,2,item.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim,multipart:upload);
        var old=Enumerable.Range(1,12).Select(i=>600000L+i).ToArray();
        db.RecordPartCids(claim,parts,old);
        var post=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",22,"BV0000000022");
        first.Cancel();
        CreatorDirectory DirectoryFor(string reason,int state=-2)=>start with{Captured=DateTimeOffset.UtcNow,
            Videos=[..start.Videos,new(post.Aid,post.Bvid,post.Title,state,reason)]};
        string Snapshot(string name){
            var path=Path.Combine(root,name+".db");
            using var copy=new SqliteConnection("Data Source="+path);
            using var source=new SqliteConnection("Data Source="+RuntimePaths.Database);
            source.Open();copy.Open();source.BackupDatabase(copy);
            return path;
        }
        NativeReview Current()=>db.NativeReviews(uid).Single();
        bool OldParts(NativeReview row)=>db.PriorSeriesParts(post,row)?.Select(p=>p.UploadedCid).SequenceEqual(old)==true;
        check(Current().SeriesRound is {Level:0} round&&round.SourceHash==oldHash&&OldParts(Current()),
            "保留旧稿无尾档、原始摘要与十二个有序 CID");
        var detail=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
            archive=new{mid=uid,aid=post.Aid,bvid=post.Bvid,title=post.Title,state=-2,state_desc="退回仅自见",
                reject_reason="稿件中发现露点。",tid=27,copyright=1,season_id=0},
            videos=old.Select((cid,i)=>new{cid,page=i+1,mid=uid,aid=post.Aid,bvid=post.Bvid})
        }),uid,post);
        var specific=NativeCreator.ArchiveReason(detail.Status,detail.Explanation);
        check(detail.OwnerConfirmed&&detail.PartCids==JsonSerializer.Serialize(old)&&specific.Contains("露点")&&
            generic!=specific,"本人详情与目录摘要分别取证");
        void ObserveOwner()=>db.ObserveReviews(uid,DirectoryFor(specific),checkedAids:new HashSet<long>{post.Aid});
        // Fork before the first review. Let the production observation APIs
        // create each historical state instead of patching serialized rows.
        var legacyPath=Snapshot("存量详情退回");
        var lockedPath=Snapshot("单稿锁定");
        ObserveOwner();
        var held=db.PostingHolds(uid).Single();
        check(held is {Episode:2,RequiresManualCheck:true,NeedsNewSource:true,CheckBlock:"",SeriesEnabled:true}&&
            held.Review?.Action==NativeReview.SexualHold&&held.Review.Reason.Contains("露点")&&held.ReviewResult.Contains("露点")&&
            held.Receipt==post&&held.AffectedVersion=="分 P · 不加片尾"&&db.NativeSeriesHolds(uid).Length==0,
            "露点仅停当集，名单显示原始分 P 版本、审核原因和回执");
        db.ObserveReviews(uid,DirectoryFor(generic));
        check(db.PostingHolds(uid).Single()==held&&!Current().CanEdit,"完整目录笼统退回不能冲掉本人详情明确限制");
        db.SetSeriesSplit(uid,"90312",100,72,DirectoryFor(generic),series);
        var selected=db.PostingHolds(uid).Single();
        check(selected.Policy?.Recipe==series&&selected.Policy.Token!=held.Policy?.Token&&selected.Review==held.Review&&
            !db.CurrentRevisionMode(Current()),"改整部默认切段不解除本集停投");
        await Refuse(()=>db.InspectPostingHoldAsync(uid,selected,DirectoryFor(generic),ct),"不能核准原样重投");
        string original=Path.Combine(root,"原始版本.mp4"),replacement=Path.Combine(root,"核准版本.mp4");
        File.Move(raw,original);
        await Source("yellow");
        string digest=MediaEngine.Hash(raw);
        Task Restore(string? version)=>db.ResumeVerifiedHoldAsync(uid,selected,DirectoryFor(generic),ct,single,version,null);
        await Refuse(()=>Restore(null),"只换片不等于核准恢复");
        var proof=await db.InspectPostingHoldAsync(uid,selected,DirectoryFor(generic),ct);
        using(var background=new Store(Snapshot("后台换片"))){
            var gate=NativeAutoSlot.Arm(background,uid,null,true,DateTimeOffset.UtcNow,true);
            var previewFolder=Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(previewFolder);
            var preview=Path.Combine(previewFolder,"打码预览.mp4");
            File.Copy(raw,preview);
            File.Copy(original,raw,true);
            string backup="";
            var copy=new AnimeMosaicResult(raw,oldHash,preview,digest,1,"合成片");
            try{
                var savedControl=background.Control();
                check(gate.CoversMosaic(background,uid,selected)&&!gate.CoversMosaic(background,uid+1,selected),
                    "换片仅限已有授权的同一账号和整部分 P");
                await MosaicApprovalChecks.Run(background,uid,selected,DirectoryFor(generic),gate,copy,ct,check);
                var gonePath=Snapshot("已删除原稿审阅");
                using(var gone=new Store(gonePath)){
                    var grant=NativeAutoSlot.Arm(gone,uid,null,true,DateTimeOffset.UtcNow,true);
                    var empty=start with{Captured=DateTimeOffset.UtcNow};
                    var deletion=new MosaicRemoval(post,JsonSerializer.Serialize(old),DateTimeOffset.UtcNow);
                    await Refuse(()=>gone.InspectPostingHoldAsync(uid,selected,empty,ct),"目录未见旧稿不能代替本人确认");
                    await Refuse(()=>gone.InspectPostingHoldAsync(uid,selected,empty,ct,deletion with{Cids="[1,2]"}),"旧稿 CID 不符不得换片");
                    await Refuse(()=>gone.InspectPostingHoldAsync(uid,selected,empty,ct,deletion with{Checked=DateTimeOffset.UtcNow.AddMinutes(-6)}),
                        "过期本人详情不得换片");
                    await Refuse(()=>gone.InspectPostingHoldAsync(uid,selected,empty,ct,deletion with{Post=post with{Aid=23}}),"跨稿号不得换片");
                    var occupied=empty with{Videos=[..empty.Videos,new(42,"BV0000000042","第2话『星港』【繁中字幕】",0,"")]};
                    await Refuse(()=>gone.InspectPostingHoldAsync(uid,selected,occupied,ct,deletion),"同话异标题已有稿不得另投");
                    var gonePlan=gone.MosaicPlan(uid,selected,empty,deletion);
                    check(gonePlan is {State:-100,KeepRound:true}&&gonePlan.Deletion==deletion&&gonePlan.Recipe==single,
                        "已删且仅有原内容退回，审阅保留已确认的分 P 方案");
                    string firstBackup="";
                    await gone.ApplyReviewedMosaicAsync(uid,selected,empty,grant,copy,gonePlan,
                        file=>firstBackup=file,ct.ThrowIfCancellationRequested,ct);
                    using var reopenedGone=new Store(gonePath);
                    var accepted=reopenedGone.NativeReviews(uid).Single();
                    check(MediaEngine.Hash(firstBackup)==oldHash&&MediaEngine.Hash(raw)==digest&&
                        accepted is {NewSplitSubmission:true,Reviewed.State:-100,ManualSource.HeldState:-100}&&
                        accepted.Reviewed.Deletion==deletion&&accepted.Reviewed.Matches(accepted)&&
                        reopenedGone.AuthorizedSeriesRevision(accepted)&&reopenedGone.ConfirmedRemovedSplit(post,accepted,empty)&&
                        reopenedGone.FindReviewMedia(accepted,ct)?.SourceDigest==digest,
                        "已删稿审阅换片后重开，只用核准原片走新分 P");
                    check(!reopenedGone.ConfirmedRemovedSplit(post,accepted,occupied)&&
                        !reopenedGone.ConfirmedRemovedSplit(post,accepted,DirectoryFor(generic))&&
                        !reopenedGone.ConfirmedRemovedSplit(post,accepted,empty with{Captured=DateTimeOffset.UtcNow.AddHours(-1)}),
                        "旧稿重现、同话有新稿、目录过期均停止另投");
                    var restricted=new RemovalObservation(RemovedArchiveResult.Protected,RemovalCode.CopyrightReturn){
                        ArchiveState=-100,StatusCode=RemovalStatus.Restricted,ApiCode=0,
                        Tags=[new("reject_reason",RemovalTerm.CopyrightRestriction)]};
                    reopenedGone.ProtectRemovedSplit(post,accepted,empty,restricted);
                    check(reopenedGone.RemovedCopyrightProtected(post)&&!reopenedGone.ConfirmedRemovedSplit(post,accepted,empty),
                        "本人详情后来新增限制须留存，旧审阅记录不能继续另投");
                    grant.Cancel();
                    File.Copy(original,raw,true);
                }
                await background.ResumeMosaicInFlow(uid,selected,DirectoryFor(generic),gate,copy,
                    file=>backup=file,ct.ThrowIfCancellationRequested,ct);
                var resumedCopy=background.NativeReviews(uid).Single();
                check(MediaEngine.Hash(backup)==oldHash&&MediaEngine.Hash(raw)==digest&&
                    background.AuthorizedSeriesRevision(resumedCopy)&&resumedCopy.Split==single&&
                    resumedCopy.Reviewed is {Accepted:null} reviewed&&reviewed.Matches(resumedCopy)&&
                    reviewed.File==raw&&reviewed.Previous==oldHash&&reviewed.Hash==digest&&reviewed.Backup==backup&&
                    reviewed.OldCids==JsonSerializer.Serialize(old)&&reviewed.Token==selected.Policy!.Token&&
                    resumedCopy.Aid==post.Aid&&background.Control()==savedControl&&
                    gate.SameWorkflow(background,uid,DateTimeOffset.UtcNow),"已确认副本沿用本集原切点，保留备份和运行授权");
                await Refuse(()=>background.ResumeMosaicInFlow(uid,selected,DirectoryFor(generic),gate,copy,
                    _=>{},ct.ThrowIfCancellationRequested,ct),"重复换片不得再次恢复");
                // The same historical multipart submission without an active
                // split policy must start a fresh ordinary round instead.
                var ordinaryPath=Snapshot("取消分 P 后审阅");
                using var ordinary=new Store(ordinaryPath);
                var latest=DirectoryFor(generic);
                var outdated=ordinary.MosaicPlan(uid,selected,latest);
                ordinary.SetSeriesSplit(uid,"90312",100,72,latest,null);
                var hold=ordinary.PostingHolds(uid).Single();
                var plan=ordinary.MosaicPlan(uid,hold,latest);
                check(outdated.Recipe==single&&plan is {Recipe:null,Selection:null,KeepRound:false}&&
                    plan.Cids==JsonSerializer.Serialize(old)&&AnimeMosaic.SavedPreview(hold)==copy,
                    "旧稿 12 P 已退出整部名单，只保留原稿编号，审阅默认普通");
                File.Copy(original,raw,true);
                await Refuse(()=>ordinary.ApplyReviewedMosaicAsync(uid,hold,latest,null,copy,outdated,
                    _=>throw new Exception("旧选择不能换片"),ct.ThrowIfCancellationRequested,ct),
                    "确认前分 P 选择变更不得沿用旧方案");
                check(MediaEngine.Hash(raw)==oldHash,"旧选择保留原片");
                string ordinaryBackup="";
                await ordinary.ApplyReviewedMosaicAsync(uid,hold,latest,null,copy,plan,
                    file=>ordinaryBackup=file,ct.ThrowIfCancellationRequested,ct);
                using var reopened=new Store(ordinaryPath);
                reopened.ObserveReviews(uid,DirectoryFor(generic));
                var restart=reopened.NativeReviews(uid).Single();
                check(restart is {ReviewedRestart:true,SeriesRound:null,Split:null,SeriesChoice:false,ManualSource:null,
                    NextAttempt:0,BeforeRestart.SeriesRound:not null}&&reopened.CurrentRevisionMode(restart)&&
                    reopened.ReviewedOriginalParts(post,restart)&&Store.ReviewedBeforePartCids(restart)==plan.Cids&&
                    reopened.FindReviewMedia(restart,ct) is {} media&&media.Source==raw&&media.SourceDigest==digest&&
                    MediaEngine.Hash(ordinaryBackup)==oldHash&&MediaEngine.Hash(raw)==digest,
                    "取消整部后审阅走普通基础版，重开保留备份、核准原片和旧 12 P 身份");
                ordinary.SetSeriesSplit(uid,"90312",100,72,DirectoryFor(generic),series);
                check(!reopened.CurrentRevisionMode(restart),"已审阅后改模式，旧普通授权不能继续提交");
            }finally{
                gate.Cancel();
                if(MediaEngine.Hash(raw)!=digest)File.Copy(preview,raw,true);
            }
        }
        check(proof.Changed&&proof.Version.Length==64&&digest!=oldHash&&db.PostingHolds(uid).Single()==selected,
            "以目录摘要核对新片，保留详情限制直至用户明确确认");
        File.Move(raw,replacement);
        await Source("magenta");
        await Refuse(()=>Restore(proof.Version),"核对新片 A 后换成新片 B 不得恢复");
        string changed=Path.Combine(root,"未经核准版本.mp4");
        File.Move(raw,changed);
        File.Move(replacement,raw);
        using(var fresh=new Store(RuntimePaths.Database)){
            fresh.ObserveReviews(uid,DirectoryFor(generic));
            check(fresh.PostingHolds(uid).Single()==selected&&fresh.PostingHolds(uid+1).Length==0,
                "重开库仍停投，账号隔离");
            await fresh.ResumeVerifiedHoldAsync(uid,selected,DirectoryFor(generic),ct,single,proof.Version,null);
        }
        var resumed=Current();
        check(resumed is {Attempt:-1,Action:NativeReview.ReplacedAction,SeriesRound:{Level:0},CanSubmitRevision:true}&&
            resumed.Input?.Digest==digest&&resumed.Split==single&&resumed.RestartAid==post.Aid&&OldParts(resumed)&&
            db.CurrentRevisionMode(resumed)&&db.AuthorizedSeriesRevision(resumed)&&db.PostingHolds(uid).Length==0,
            "用户核准的无尾单集优先，旧 AID 与 CID 可核实，固定新片版本");
        await Refuse(()=>Restore(proof.Version),"旧名单不可重复授权");
        void Replay(NativeReview expected,string phase){
            db.ObserveReviews(uid,DirectoryFor(generic));
            ObserveOwner();
            db.ObserveReviews(uid,DirectoryFor(generic));
            check(Current()==expected&&db.NativePosts(uid).Single()==post&&db.PostingHolds(uid).Length==0,
                phase+" · 同回执目录摘要与本人详情交替回读不重置授权");
        }
        Replay(resumed,"出片前");
        var permit=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        bool Active()=>permit.SameScope(db,uid,DateTimeOffset.UtcNow);
        var view=DirectoryFor(generic);
        check(db.ReviewCandidates(uid,db.ReviewScope(uid,permit,view,false)).SequenceEqual([resumed])&&
            db.SeriesSplitSettings(uid).Single().Recipe==series,"候选仅一份，整部默认保持六秒");
        var rendered=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,resumed,view,resumed.Tail,null,ct,Active)
            ??throw new Exception("核准后未按本集新素材出片");
        var ready=Current();
        Replay(ready,"出片后");
        var managed=db.ManagedRevision(uid,permit,DirectoryFor(generic))??throw new Exception("核准单集未进入受管队列");
        check(managed.Revision==ready&&managed.Parts is {Length:12} created&&created.All(p=>
            p.Start==(p.Number-1)*5&&Math.Abs(p.Duration-p.EncodedSeconds)<.15&&p.Sha256!=parts[p.Number-1].Sha256)&&
            ready.Input?.Digest==digest&&OldParts(ready),"同稿全 12 P 已换片，无尾且保留单集五秒切点");
        File.Move(raw,replacement);
        File.Copy(changed,raw);
        await Refuse(()=>db.RequirePublishQualityAsync(managed,ct),"出片后原片被替换，上传前拒绝");
        File.Move(replacement,raw,true);
        using(var opened=await NativePartUpload.OpenAsync(managed,ready.Digest,db,[managed],ct.ThrowIfCancellationRequested,
            new Progress<NativeProgress>(),ct))check(true,"核准版本全量通过本地文件锁、画质与指纹检查");
        var next=old.Select(cid=>cid+10000).ToArray();
        using(var disabled=new Store(Snapshot("停用上传"))){
            disabled.SetPermission("90312","upload",false);
            check(!disabled.CurrentRevisionMode(ready)&&!disabled.AuthorizedSeriesRevision(ready),
                "投稿开关关闭使原有单集授权不可执行");
            try{disabled.BeginOriginalEdit(post,ready,next[0],old[0],next,old);throw new Exception("停用后误登记");}
            catch(InvalidDataException){check(disabled.NativeReviews(uid).Single().PendingEdit==null,"权限变化不得登记编辑");}
        }
        // Exercise the real edit preflight with the generic directory and the
        // matching, more specific owner-side rejection. All HTTP is isolated.
        using(var edited=new Store(Snapshot("同稿回读"))){
            await SeriesReeditChecks.Run(edited,DirectoryFor(generic),post,managed,Active,check,ct);
            var accepted=edited.NativeReviews(uid).Single();
            check(accepted is {Attempt:0,ManualSource:null,BeforeRestart:null,SeriesRound:{SelectedForEpisode:true,Level:0} approved}&&
                approved.SourceHash==digest&&approved.Base==single&&approved.Token==selected.Policy!.Token&&
                edited.PostingHolds(uid).Length==0,"同稿确认消耗一次授权，保存本集实际新原片和无尾档");
            var normal=DirectoryFor("退回仅自见 · 请修改") with {Captured=DateTimeOffset.UtcNow};
            edited.ObserveReviews(uid,normal);
            var upgraded=edited.NativeReviews(uid).Single();
            check(upgraded is {NextAttempt:1,ManualSource:null,SeriesRound:{SelectedForEpisode:true}}&&
                upgraded.Input?.Digest==digest&&upgraded.Split?.Seconds==5&&edited.AuthorizedSeriesRevision(upgraded),
                "新回执普通退回应在已核对的单集原片上切第一档，不能回旧片或整部参数");
        }
        var sent=db.BeginOriginalEdit(post,ready,next[0],old[0],next,old);
        check(sent.PendingEdit?.BeforePartCids==JsonSerializer.Serialize(old)&&sent.PendingEdit.PartCids==JsonSerializer.Serialize(next),
            "仅登记旧新 CID 全量对应的编辑待核断点");
        using(var restart=new Store(RuntimePaths.Database)){
            restart.ObserveReviews(uid,DirectoryFor(generic));
            var after=restart.NativeReviews(uid).Single();
            check(after==sent&&!after.CanEdit&&restart.NativePosts(uid).Single()==post&&
                !restart.AuthorizedSeriesRevision(after)&&restart.PostingHolds(uid).Length==0,
                "登记后中断，重开库只回读，不重复授权、不按未投重发");
        }
        permit.Cancel();

        async Task CheckStoredHold(string path,bool locked){
            const string legacy="原稿详情触发涉色情单集停投",lockReason="锁定 · 涉色情";
            int state=locked?-4:-2;
            string label=locked?"单稿锁定":"存量详情退回";
            string summary=locked?lockReason:generic;
            CreatorDirectory Read()=>DirectoryFor(summary,state);
            using var isolated=new Store(path);
            NativeReview Review()=>isolated.NativeReviews(uid).Single();
            isolated.ObserveReviews(uid,Read());
            if(!locked){
                isolated.NoteOriginalDecision(Review(),"sexual_hold");
                isolated.ObserveReviews(uid,Read());
            }
            var hold=isolated.PostingHolds(uid).Single();
            check(hold is {RequiresManualCheck:true,NeedsNewSource:true,CheckBlock:""}&&hold.Receipt==post&&
                hold.Review is {Action:NativeReview.SexualHold,CanEdit:false,SeriesRound:{Level:0}} prior&&
                prior.Reason==(locked?lockReason:legacy),label+" · 保留原始原因，只允许核对新片");
            foreach(string ban in new[]{"禁止重投","无权投稿","权限不足"}){
                var rejected=DirectoryFor(summary+" · "+ban,state);
                await Refuse(()=>isolated.InspectPostingHoldAsync(uid,hold,rejected,ct),label+" · 核对拦截"+ban);
            }
            await Refuse(()=>isolated.ResumeVerifiedHoldAsync(uid,hold,Read(),ct,single,null,null),
                label+" · 已换片仍需手动核对");
            var verified=await isolated.InspectPostingHoldAsync(uid,hold,Read(),ct);
            check(verified.Changed&&isolated.PostingHolds(uid).Single()==hold,label+" · 核对不自动解禁");
            await Refuse(()=>isolated.ResumeVerifiedHoldAsync(uid,hold,DirectoryFor(summary+" · 禁止重投",state),
                ct,single,verified.Version,null),label+" · 核对后新增禁令仍须拦截");
            await isolated.ResumeVerifiedHoldAsync(uid,hold,Read(),ct,single,verified.Version,null);
            var revision=Review();
            isolated.ObserveReviews(uid,Read());
            check(Review()==revision&&revision is {CanSubmitRevision:true,Action:NativeReview.ReplacedAction,
                Attempt:-1,ManualSource:not null,NextAttempt:0}&&revision.Split==single&&revision.Input?.Digest==digest&&
                revision.RestartAid==post.Aid&&isolated.AuthorizedSeriesRevision(revision)&&
                isolated.PriorSeriesParts(post,revision)?.Select(p=>p.UploadedCid).SequenceEqual(old)==true&&
                isolated.PostingHolds(uid).Length==0,label+" · 新片恢复分 P，保留同稿原始编号与授权");
            var scope=NativeAutoSlot.Arm(isolated,uid,null,true,DateTimeOffset.UtcNow,true);
            try{
                var directory=Read();
                check(isolated.ReviewCandidates(uid,isolated.ReviewScope(uid,scope,directory,false)).SequenceEqual([revision]),
                    label+" · 仅一份可执行的原稿修订");
                // This branch predates the render. Its own database must
                // explicitly register and verify the isolated 12-part output.
                await Refuse(()=>{
                    isolated.SavePartRevision(revision,rendered,digest,managed.Parts!);
                    return Task.CompletedTask;
                },label+" · 拒绝借用其他资料库的正式组");
                string stage=Directory.CreateDirectory(Path.Combine(NativeReviewMedia.OutputFolder(uid),
                    $"{post.Aid}-分P-{Guid.NewGuid():N}")).FullName;
                var staged=managed.Parts!.Select(p=>{
                    var target=Path.Combine(stage,$"P{p.Number:D3}.mp4");
                    File.Copy(p.File,target,false);
                    return p with{File=target};
                }).ToArray();
                var registered=await isolated.PublishParts(isolated.PartDestination(uid,post.Collection,post.Episode),
                    stage,staged,raw,digest,single,ct.ThrowIfCancellationRequested,ct);
                isolated.SavePartRevision(revision,rendered with{Output=registered[0].File},digest,registered);
                var queued=isolated.ManagedRevision(uid,scope,directory)??throw new Exception(label+" 未进入分 P 队列");
                var fork=Path.Combine(root,label+"核准换片另投.db");
                using(var from=new SqliteConnection("Data Source="+path))
                using(var to=new SqliteConnection("Data Source="+fork)){
                    from.Open();to.Open();from.BackupDatabase(to);
                }
                using(var copy=new Store(fork)){
                    var fallback=NativeAutoSlot.Arm(copy,uid,null,true,DateTimeOffset.UtcNow,true);
                    try{
                        var pending=copy.ManagedRevision(uid,fallback,directory)!;
                        var changed=pending.Revision!;
                        void Take()=>fallback.Take(copy,uid,pending,new(1,"动画","动画"),DateTimeOffset.UtcNow);
                        await Refuse(()=>{Take();return Task.CompletedTask;},label+" · 未核原稿与换片证明不得另投");
                        await Refuse(()=>{fallback.ConfirmEditUnavailable(pending);return Task.CompletedTask;},
                            label+" · 不能借用普通稿的不可编辑决定");
                        var listed=directory.Videos.Single(v=>v.Aid==post.Aid);
                        var detail=new NativeArchiveReadback(uid,post.Aid,post.Bvid,post.Title,state,locked?"锁定":"退回仅自见",
                            "涉色情",old.Length,1420,null,1,1,!locked,true){
                                PartCids=JsonSerializer.Serialize(old),OwnerConfirmed=true,Auditing=false};
                        check(copy.SameReturnedFile(post,changed,detail)&&Store.AllowsSplitCorrection(changed,listed,detail)&&
                            !Store.AllowsSplitCorrection(changed,listed with{Reason=summary+" · 禁止重投"},detail)&&
                            !Store.AllowsSplitCorrection(changed,listed,detail with{Explanation="版权原因，要求授权"}),
                            label+" · 泛化列表核对原稿详情和新片证明，新增限制不得投稿");
                        fallback.AllowSplitSubmission(pending,new(post,detail));
                        Take();
                        var origin=copy.ReplacementOrigin(changed,copy.Shows().Single(s=>s.Id=="90312"),100,fallback);
                        var claimNew=new NativePost(uid,72,2,pending.Title,changed.Digest,0,"","传输中",DateTimeOffset.UtcNow);
                        var outgoing=pending with{ContinuousReview=(fallback,[])};
                        using var lease=NativeTransferLease.Begin(fork,uid);
                        copy.ClaimPost(claimNew,changed,fallback,outgoing,lease);
                        check(!fallback.IsEditUnavailable(changed)&&fallback.OwnsClaim(outgoing)&&origin?.EditUnavailable==false&&
                            copy.PreviousForCleanup(uid).Contains(post),label+" · 确认换片后只领取一份新稿，不伪造编辑权限，保留原回执");
                        copy.RecordPartCids(claimNew,pending.Parts!,old.Select(id=>id+30000).ToArray());
                        var unknown=copy.AdvancePost(claimNew,"提交待核");
                        check(copy.ManagedRevisions(uid,fallback,directory).Length==0,label+" · 提交待核不得再领取");
                        var accepted=copy.AdvancePost(unknown,"已受理",323,"BV0000000323",changed,origin);
                        fallback.Complete(copy,accepted);
                        check(copy.NativeReviews(uid).Single(x=>x.Aid==accepted.Aid) is {SeriesRound:{} nextRound}&&
                            nextRound.SourceHash==digest&&nextRound.Level==0&&nextRound.Base==single&&
                            copy.NativePosts(uid).Single()==accepted,label+" · 模拟受理后保留换片版本、分段与原档位");
                    }finally{fallback.Cancel();}
                }
                var owner=directory.Videos.Single(v=>v.Aid==post.Aid) with{
                    Reason=locked?lockReason:"退回仅自见 · 涉色情"};
                await SeriesReeditChecks.Run(isolated,directory,post,queued,
                    ()=>scope.SameScope(isolated,uid,DateTimeOffset.UtcNow),check,ct,owner);
                check(isolated.NativePosts(uid).Single().Aid==post.Aid&&Review().SeriesRound?.SourceHash==digest,
                    label+" · 兼容旧版同稿编辑的历史回执，全量回读新分段");
            }finally{scope.Cancel();}
        }
        await CheckStoredHold(legacyPath,false);
        await CheckStoredHold(lockedPath,true);
    }
}
