using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SeriesPartChecks {
    internal static async Task Run(Store db,MediaFolders folders,string quick,string tail,string ff,
        Func<string,int,bool,Task> clip,Action<bool,string> check,CancellationToken ct,bool editing){
        const long uid=927;
        const string show="星港";
        int next=100;
        var videos=new List<DirectoryVideo>();
        CreatorDirectory DirectoryState()=>new(DateTimeOffset.UtcNow,[..videos],
            [new(72,"全12集【星港】【简中字幕】周三更新",0,0,[],true)],1);
        var root=Directory.CreateDirectory(NativeReviewMedia.OutputFolder(uid)).FullName;
        var owner=db.Shows().Single(s=>s.Season=="72");
        string Title(int n)=>$"第{n}话『星港』【简中字幕】";
        foreach(int episode in new[]{2,8,11}){
            string source=MediaLibraryPaths.EpisodePath(folders.Download,show,episode);
            if(episode!=2)await clip(source,episode*100,episode==8);
            var output=MediaLibraryPaths.EpisodePath(folders.Output,show,episode);
            var original=await LocalEpisodeRender.PrepareAsync(source,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
            NativeReview? prior=null;
            for(int attempt=0;attempt<3;attempt++){
                var hash=attempt==0?original.OutputHash:(next+1).ToString("X64");
                var post=new NativePost(uid,72,episode,Title(episode),hash,0,"","传输中",DateTimeOffset.UtcNow);
                if(prior!=null){
                    string path=Path.Combine(root,$"{prior.Aid}-{prior.Action}-{Guid.NewGuid():N}.mp4");
                    File.WriteAllText(path,"simulated render "+next);
                    db.SaveRevision(prior,new CutResult(path,hash,null!){Source=source,SourceWidth=1920,SourceHeight=1080},original.SourceHash);
                    prior=db.NativeReviews(uid).Single(r=>r.Aid==prior.Aid);
                }
                var link=prior==null?null:db.ReplacementOrigin(prior,owner,100);
                db.ClaimPost(post,prior);
                var accepted=db.AdvancePost(db.AdvancePost(post,"提交待核"),"已受理",++next,"BV"+next.ToString("D10"),prior,link);
                videos.Add(new(accepted.Aid,accepted.Bvid,accepted.Title,-2,"退回仅自见 · 稿件中发现问题。"));
                db.ObserveReviews(uid,DirectoryState());
                prior=db.NativeReviews(uid).Single(r=>r.Aid==next);
            }
            check(prior?.Action==NativeReview.Stop&&(episode==11)==db.SeriesUploadHeld(owner.Id),$"第 {episode} 集三次退回，按不同集数停投");
            if(episode==8){
                // A pre-upgrade receipt for a fourth attempt. This row must
                // remain read-only even when the user later chooses one split.
                var second=db.NativeReviews(uid).Single(r=>r.Episode==8&&r.Attempt==1);
                var final=prior! with{Action=NativeReview.Final,Output=second.Output,Digest=second.Digest,Input=second.Input};
                var post=db.NativePosts(uid).Single(p=>p.Episode==8);
                using(var fixture=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                    fixture.Open();
                    using var command=fixture.CreateCommand();
                    command.CommandText="""
                        UPDATE native_reviews SET record=$record WHERE uid=$uid AND aid=$aid;
                        INSERT INTO native_previous VALUES($uid,$aid,$receipt);
                        UPDATE native_posts SET aid=0,bvid='',stage='提交待核' WHERE uid=$uid AND aid=$aid;
                        """;
                    command.Parameters.AddWithValue("$record",JsonSerializer.Serialize(final));
                    command.Parameters.AddWithValue("$uid",uid);
                    command.Parameters.AddWithValue("$aid",post.Aid);
                    command.Parameters.AddWithValue("$receipt",JsonSerializer.Serialize(post));
                    command.ExecuteNonQuery();
                }
                var link=final.Replaces! with{OriginalAid=final.Aid,OriginalBvid=final.Bvid};
                var fourth=db.AdvancePost(post with{Aid=0,Bvid="",Stage="提交待核"},"已受理",++next,
                    "BV"+next.ToString("D10"),final,link);
                videos.Add(new(fourth.Aid,fourth.Bvid,fourth.Title,-2,final.Reason));
                db.ObserveReviews(uid,DirectoryState());
                check(db.NativeReviews(uid).Single(r=>r.Aid==fourth.Aid) is {Attempt:3,Action:NativeReview.Stop}&&
                    !db.SeriesUploadHeld(owner.Id),"旧版最长稿重复一次只算同一集，不提前累计整部");
            }
        }
        var initial=DirectoryState();
        var held=db.PostingHolds(uid);
        var series=held.Single(h=>h.Episode==0);
        var chosen=held.Single(h=>h.Episode==8);
        check(held.Length==4&&!chosen.SeriesEnabled&&db.Shows().Single(s=>s.Id==owner.Id) is {Tracking:true,Download:true,Upload:false},
            "不连续的 2、8、11 触发整部停投，保留追踪下载");
        EpisodeSplit recipe=new(1,AutoTailKind.First){NoTail=true,PartTails=[new(2,AutoTailKind.First,false,tail)]};
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        bool unchanged()=>db.PostingHolds(uid).Contains(chosen)&&NativeAutoSlot.PreviewSingleSplits(db,uid).Count==0;
        foreach(var (state,why) in new[]{(0,"已公开"),(-6,"审核中"),(-2,"权利人投诉")}){
            var conflict=initial with{Videos=[..initial.Videos,new(333,"BV0000000333",Title(8),state,why)]};
            try{await db.ResumePostingHoldAsync(uid,chosen,conflict,ct,recipe);throw new Exception("越权放行");}
            catch(InvalidDataException){check(unchanged(),why+"禁止同集例外");}
        }
        var note=await db.ResumePostingHoldAsync(uid,chosen,initial,ct,recipe);
        var active=db.NativeReviews(uid).Single(r=>r.Aid==chosen.Aid);
        bool seriesHeld()=>db.Shows().Single(s=>s.Id==owner.Id).Upload==false&&db.NativeSeriesHolds(uid).Single()==series.Series;
        check(note.Contains("仅授权该集")&&seriesHeld()&&active.Split==recipe&&db.SingleSplitAuthorized(uid,active)&&
            !db.SingleSplitAuthorized(uid+1,active)&&!db.SingleSplitAuthorized(uid,active with{Episode=2}),
            "同账号仅放行用户选择的 E8，整部停投不变");
        var now=DateTimeOffset.UtcNow;
        using var read=new Store(RuntimePaths.Database);
        var grant=NativeAutoSlot.Arm(read,uid,null,true,now,true);
        bool Current()=>grant.SameScope(read,uid,DateTimeOffset.UtcNow);
        check(Current()&&grant.Approved.Count==0&&grant.ApprovedSingleSplits.Single().Episode==8&&
            !grant.HasCollection(72)&&grant.CoversEpisode(72,8)&&!grant.CoversEpisode(72,2)&&
            read.ReviewCandidates(uid,read.ReviewScope(uid,grant,initial,false)) is [var selected]&&selected==active,
            "跨连接仅精确原稿参与自动出片，未获得普通和历史稿权限");
        var cut=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,active,initial,"",null,ct,Current);
        var reasons=new Dictionary<(long Collection,int Episode),string>();
        var eligible=read.ManagedRevisions(uid,grant,initial,reasons);
        check(cut!=null&&eligible is [{Episode:8,Parts.Length:2}],"仅 E8 真出片并进入执行队列 "+string.Join(",",reasons.Values));
        var item=eligible.Single();
        var revision=item.Revision!;
        var originalRevision=revision;
        var legacy=revision with{OutputCaption="繁中",SplitCaption=null};
        check(legacy.SubmittedTitle==legacy.Title&&(legacy with{SplitCaption="未知"}).SubmittedTitle==legacy.Title&&
            (legacy with{SplitCaption="繁中",PartList=null}).SubmittedTitle==legacy.Title,
            "旧分 P 未绑定本次字幕、字幕未知或无分 P 清单时保留原题");
        using var captionScan=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离字幕",100000,[],TimeSpan.Zero){Caption="繁中"}));
        try{await read.RequirePublishQualityAsync(item,ct);throw new Exception("字幕冲突未停止");}
        catch(InvalidDataException ex)when(ex.Message.Contains("实片字幕")){}
        item=read.ManagedRevisions(uid,grant,initial).Single();
        revision=item.Revision!;
        check(revision==(originalRevision with{SplitCaption="繁中"})&&
            revision.Title==Title(8)&&item.Title==Title(8).Replace("简中","繁中")&&
            !grant.Includes(item with{Title=revision.Title})&&read.NativePosts(uid).Single(p=>p.Aid==revision.Aid).Title==revision.Title,
            "实片字幕改变仅重排本次标题，原稿身份、单集授权和分 P 清单不变");
        await read.RequirePublishQualityAsync(item,ct);
        var old=db.NativeReviews(uid).Single(r=>r.Episode==8&&r.LegacyFinalReceipt);
        foreach(var status in new[]{(0,"已公开"),(-6,"审核中"),(-2,"权利人投诉"),(-2,"原状态变化")}){
            var changed=initial with{Videos=initial.Videos.Select(v=>v.Aid==old.Aid?
                v with{State=status.Item1,Reason=status.Item2}:v).ToArray()};
            check(read.ManagedRevisions(uid,grant,changed).Length==0,$"旧版最后一稿出现{status.Item2}不继续");
        }
        check(grant.Includes(item)&&!grant.Includes(item with{Revision=null})&&
            !grant.Includes(item with{Revision=revision with{SingleSplit=revision.SingleSplit! with{Token=Guid.NewGuid()}}})&&
            !grant.Includes(item with{Parts=[item.Parts![0]]}),"伪造或删 P、改令牌和新稿均不可领用");
        if(editing){
            var existing=read.NativePosts(uid).Single(p=>p.Aid==revision.Aid);
            await SplitEditHttpChecks.Run(read,initial,existing,item,Current,check,ct);
            var sending=read.BeginOriginalEdit(existing,revision,10001,9999,[10001,10002]);
            check(Current()&&seriesHeld()&&grant.CoversEpisode(72,8)&&!grant.AllowsReview(sending)&&
                !read.SingleSplitAuthorized(uid,revision)&&read.ManagedRevision(uid,grant,initial)==null,
                "同 AID 编辑已发送，仅保留跟踪，禁止取旧记录另投");
            var accepted=read.FinishOriginalEdit(sending,NativeEditOutcome.Submitted);
            NativeArchiveReadback Reply(long[] ids)=>NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
                archive=new{mid=uid,aid=existing.Aid,bvid=existing.Bvid,title=item.Title,state=0,state_desc="开放浏览",videos=ids.Length},
                videos=ids.Select((cid,i)=>new{cid,index=i+1,title=item.Parts![i].Title,mid=uid,aid=existing.Aid,bvid=existing.Bvid,
                    duration=(int)item.Parts[i].EncodedSeconds}).ToArray()
            }),uid,existing with{Title=item.Title});
            check(!read.MatchOriginalEdit(existing,accepted,Reply([10001,10002]) with{Title=existing.Title})&&
                !read.MatchOriginalEdit(existing,accepted,Reply([10001]))&&
                !read.MatchOriginalEdit(existing,accepted,Reply([10002,10001]))&&
                !read.MatchOriginalEdit(existing,accepted,Reply([10001,30002]))&&Current()&&
                read.NativePosts(uid).Contains(existing)&&read.NativeReviews(uid).Contains(accepted),
                "缺 P、顺序错误或换第二 P 只跟踪，不清除在途记录");
            check(read.MatchOriginalEdit(existing,accepted,Reply([10001,10002])),"同 AID 两 P 身份均核准后登记编辑结果");
            var confirmed=read.NativePosts(uid).Single(p=>p.Aid==existing.Aid);
            var tracking=read.NativeReviews(uid).Single(r=>r.Aid==confirmed.Aid);
            check(Current()&&seriesHeld()&&confirmed.Sha256==revision.Digest&&confirmed.Bvid==existing.Bvid&&
                confirmed.Title==item.Title&&confirmed.Title!=existing.Title&&tracking.BeforeRestart?.Title==existing.Title&&
                tracking.SingleSplit==revision.SingleSplit&&tracking.Split==recipe&&read.SingleSplitMembership(confirmed,grant)&&
                !grant.AllowsReview(tracking)&&!read.SingleSplitAuthorized(uid,revision),
                "确认结果以同稿身份写入完整清单，旧授权只准回查");
            var updated=initial with{Captured=DateTimeOffset.UtcNow,Videos=initial.Videos.Select(v=>v.Aid==existing.Aid?
                v with{Title=confirmed.Title,State=0,Reason="开放浏览"}:v).ToArray()};
            db.ObserveReviews(uid,updated);
            var visible=read.NativeReviews(uid).Single(r=>r.Aid==confirmed.Aid);
            var prior=updated with{Videos=updated.Videos.Where(v=>v.Aid!=confirmed.Aid).ToArray()};
            var reduced=read.RevisionDirectory(uid,prior,72);
            check(visible.Passed&&Current()&&seriesHeld()&&read.SingleSplitMembership(confirmed,grant)&&
                reduced.Videos.All(v=>v.Title!=confirmed.Title&&v.Title!=existing.Title)&&read.ManagedRevision(uid,grant,updated)==null,
                "同稿公开后仍可核序，旧版多次退回不误报同集");
            db.ObserveReviews(uid,initial with{Captured=DateTimeOffset.UtcNow,Videos=initial.Videos.Select(v=>
                v.Aid==existing.Aid?v with{Title=confirmed.Title}:v).ToArray()});
            var failed=read.NativeReviews(uid).Single(r=>r.Aid==confirmed.Aid);
            check(failed.Action==NativeReview.Stop&&!failed.CanEdit&&seriesHeld()&&
                NativeAutoSlot.PreviewSingleSplits(db,uid).Count==0&&!Current()&&
                db.PostingHolds(uid).Select(x=>x.Episode).Order().SequenceEqual([0,2,8,11]),
                "同 AID 试投再退回，仅恢复本集停投，不开启下一次重试");
            return;
        }
        try{grant.Take(read,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);throw new Exception("编辑可用性未核实");}
        catch(InvalidDataException){check(!grant.IsEditUnavailable(revision),"尚未核实旧稿不可编辑，分 P 不得直接另投");}
        grant.ConfirmEditUnavailable(item);
        check(grant.IsEditUnavailable(revision),"平台明确不允许原稿编辑才可采用同一份分 P 新稿");
        grant.Take(read,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);
        check(grant.IsEditUnavailable(revision),"准确领取同一份成片后仍保留原稿不可编辑的判断");
        var upload=item with{ContinuousReview=(grant,[])};
        var permission=typeof(NativeCreator).GetMethod("Permission",BindingFlags.NonPublic|BindingFlags.Static)!;
        bool ValidPermission(CreatorQueueItem? current,NativePost? saved=null){
            try{return permission.Invoke(null,[read,"72",8,current,saved==null?null:grant,saved]) is ShowRow;}
            catch(TargetInvocationException e) when(e.InnerException is InvalidDataException){return false;}
        }
        check(ValidPermission(upload)&&!ValidPermission(item)&&!ValidPermission(null),"发布前仅允许已领取的本次指定稿");
        var pending=new NativePost(uid,72,8,item.Title,revision.Digest,0,"","传输中",DateTimeOffset.UtcNow);
        var origin=read.ReplacementOrigin(revision,owner,100);
        read.ClaimPost(pending,revision,multipart:upload);
        check(Current()&&ValidPermission(upload)&&read.ManagedRevisions(uid,grant,initial).Length==0,
            "旧稿归档后保持当前传输授权，不重复领取");
        foreach(long[] wrong in new long[][]{[10],[10,10],[10,0]}){
            try{read.RecordPartCids(pending,item.Parts!,wrong);throw new Exception("无效媒体编号");}
            catch(InvalidDataException){check(read.PartMembershipManifest(pending)==revision.PartList,"媒体编号不完整、重复或无效不写入");}
        }
        read.RecordPartCids(pending,item.Parts!,[10001,10002]);
        var nextPost=read.AdvancePost(pending,"提交待核");
        check(Current()&&ValidPermission(upload),"最后提交时核对同一清单和原始授权");
        var saved=read.AdvancePost(nextPost,"已受理",251,"BV0000000251",revision,origin);
        grant.Complete(read,saved);
        check(seriesHeld()&&Current()&&saved.Title==item.Title&&saved.Title!=revision.Title&&ValidPermission(null,saved)&&!ValidPermission(upload)&&
            !ValidPermission(null,saved with{Aid=999})&&read.ManagedRevisions(uid,grant,initial).Length==0,
            "模拟受理只允许同一新回执核序，未放开整部、其他集或下一轮");
        var manifest=read.PartMembershipManifest(saved)??throw new Exception("受理后缺少分 P 清单");
        var submitted=JsonSerializer.Deserialize<EpisodePart[]>(manifest)!;
        check(submitted is [{UploadedCid:10001,EncodedSeconds:>59 and <61},{UploadedCid:10002,EncodedSeconds:>5 and <7}],
            "回执记录按实际传输顺序核对 CID，分段时长含逐 P 自选片尾");
        var pages=submitted.Select(p=>new {page=p.Number,cid=p.UploadedCid,part=p.Title,duration=(long)p.EncodedSeconds}).ToArray();
        JsonElement View(object[] items,long collection=0,long account=uid,int state=0)=>JsonSerializer.SerializeToElement(new{
            aid=saved.Aid,bvid=saved.Bvid,title=saved.Title,owner=new{mid=account},state,cid=1,season_id=collection,pages=items});
        long? ReadCid(object[] items)=>NativeCreator.PublicReceiptCid(saved,manifest,View(items));
        check(ReadCid(pages)==10001&&NativeCreator.PublicReceiptCid(saved,manifest,View(pages,72),true)==10001,
            "公开多 P 全序核实后仅取 pages[0].cid，忽略顶层占位 cid");
        check(ReadCid([pages[0]])==null&&ReadCid([pages[1],pages[0]])==null&&
            ReadCid([pages[0],pages[1] with{page=1}])==null&&ReadCid([pages[0],pages[1] with{cid=10001}])==null&&
            ReadCid([pages[0],pages[1] with{cid=20002}])==null,"缺页、乱序、重复序号、重复或换 CID 均拒绝入集");
        check(ReadCid([pages[0],pages[1] with{part="其他分集"}])==null&&
            ReadCid([pages[0],pages[1] with{duration=999}])==null&&ReadCid([pages[0],new{page=2,cid=10002}])==null&&
            ReadCid([pages[0],new{page=2,cid=10002,duration=6}])==10001,
            "标题缺失须有成片实测时长，任何标题或时长冲突均保留原状");
        check(NativeCreator.PublicReceiptCid(saved,manifest,View(pages,99))==null&&
            NativeCreator.PublicReceiptCid(saved,manifest,View(pages,72))==null&&
            NativeCreator.PublicReceiptCid(saved,manifest,View(pages,99),true)==null&&
            NativeCreator.PublicReceiptCid(saved,manifest,View(pages,account:928))==null&&
            NativeCreator.PublicReceiptCid(saved,manifest,View(pages,state:-2))==null&&
            NativeCreator.PublicReceiptCid(saved,null,View(pages))==null&&
            NativeCreator.PublicReceiptCid(saved,revision.PartList,View(pages))==null,
            "已绑定、账号不符、非公开、无本地清单或无上传 CID 均不追加");
        videos.Add(new(saved.Aid,saved.Bvid,saved.Title,0,"开放浏览"));
        db.ObserveReviews(uid,DirectoryState());
        check(seriesHeld()&&db.PostingHolds(uid).Select(h=>h.Episode).Order().SequenceEqual([0,2,11]),
            "单集公开不自动解禁其他集");
        var currentSeries=db.PostingHolds(uid).Single(x=>x.Episode==0);
        check(currentSeries!=series&&currentSeries.Reason.Contains("曾公开"),"原停投之一已经公开，更新提示后须重读整部记录");
        try{await db.ResumePostingHoldAsync(uid,series,DirectoryState(),ct,recipe);throw new Exception("误用过时的整部记录");}
        catch(InvalidDataException){check(seriesHeld(),"过时确认不能扩大投稿范围");}
        var summary=await db.ResumePostingHoldAsync(uid,currentSeries,DirectoryState(),ct,recipe);
        check(!db.SeriesUploadHeld(owner.Id)&&db.Shows().Single(s=>s.Id==owner.Id).Upload&&
            db.NativeReviews(uid).Where(r=>r.Action==NativeReview.ReplacedAction&&r.SingleSplit==null&&r.Split==recipe)
                .Select(r=>r.Episode).Order().SequenceEqual([2,11])&&
            NativeAutoSlot.PreviewSingleSplits(db,uid).Count==0&&!Current(),
            "另行整部恢复只处理其余终局集，旧代次不能承接扩大授权 "+summary);
        var future=new CreatorQueueItem(200,"72",show,12,Title(12),"future.mp4",
            "done","pending",false,false,false,false,null,true);
        future=future with{Fresh=new CreatorFreshProof(RuntimePaths.Database,owner.Id,100,1,0,0,new string('B',64),future,"简中")};
        check(read.SeriesSplitSettings(uid) is [var plan]&&plan.Recipe==recipe&&
            read.SeriesSplitFor(uid,future)==recipe&&read.SeriesSplitFor(uid+1,future)==null,
            "重启后当时没有原片的未来集也按名单分 P，不跨账号");
        var revisedRecipe=EpisodeSplit.DefaultSeries;
        db.SetSeriesSplit(uid,owner.Id,100,72,DirectoryState(),revisedRecipe);
        check(read.SeriesSplitFor(uid,future)==revisedRecipe&&read.NativeReviews(uid).Count(r=>r.SeriesChoice&&r.Split==revisedRecipe)==2,
            "定制同步到未来集和未提交修订，不动已受理试投");
        db.SetSeriesSplit(uid,owner.Id,100,72,DirectoryState(),null);
        check(read.SeriesSplitFor(uid,future)==null&&!read.NativeReviews(uid).Any(r=>r.SeriesChoice)&&
            read.LastSeriesSplit(uid,owner.Id,100,72)==revisedRecipe&&read.Shows().Single(s=>s.Id==owner.Id).Upload&&
            read.NativePosts(uid).Contains(saved),"移出名单保留投稿开关、预设和新受理回执，只改变未提交任务");
    }
}
