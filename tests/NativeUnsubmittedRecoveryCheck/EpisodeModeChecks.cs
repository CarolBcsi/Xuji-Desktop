using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// Synthetic receipts only. No media, encoder, login, or network client.
internal static class EpisodeModeChecks {
    internal static void Run(string path,Action<bool,string> check){
        if(RuntimePaths.TestDirectory==null||Path.GetDirectoryName(Path.GetFullPath(path))!=RuntimePaths.TestDirectory||
           File.Exists(path))throw new InvalidOperationException("仅限隔离资料库");
        const long uid=991;
        const string show="90312",reason="退回仅自见 · 请调整画面后重新提交";
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV0000000001","第1话『星港』【简中字幕】",0,"")],[new(72,"星港",0,1,[1],true)],1);
        using var db=new Store(path);
        db.UpsertLibraryShow(show,"星港","星港",[],"72");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        db.BindBangumi(show,100);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
        string Title(int episode)=>$"第{episode}话『星港』【简中字幕】";
        string Media(string name)=>Path.Combine(RuntimePaths.TestDirectory!,name+".mp4");
        CreatorQueueItem Original(int ep){
            var item=new CreatorQueueItem(ep,"72","星港",ep,Title(ep),Media("raw"+ep),"done","pending",false,false,false,false,null,true);
            return item with{Fresh=new(path,show,100,1,0,0,ep.ToString("X64"),item,"简中")};
        }
        void Change(int ep,EpisodePostingChoice? expected,EpisodeSplit? split,CreatorDirectory? view=null)=>
            db.SetEpisodePostingMode(uid,show,100,1,72,ep,view??directory,expected,split);
        bool Denied(Action change){
            try{change();return false;}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        var recipe=EpisodeSplit.DefaultSeries;
        var alternate=recipe with{Minutes=3};
        // A fresh read may settle a queued episode after ranking. A normal
        // public member is already done, regardless of the selected recipe.
        var inspection=directory with{
            Videos=[..directory.Videos,new(7,"BV0000000007","『星港』第7话【中文字幕】",0,"开放浏览"),
                new(8,"BV0000000008","第2话『故乡』",0,"开放浏览")],
            Seasons=[new(72,"星港",0,2,[1,7],true),new(73,"故乡",0,1,[8],true)]};
        var selected=Original(2);
        check(db.EpisodePostingModes(uid).Length==0&&db.SeriesSplitFor(uid,selected)==null&&
            Denied(()=>Change(2,null,recipe,directory with{Pages=2}))&&
            Denied(()=>Change(2,null,recipe,directory with{Captured=DateTimeOffset.UtcNow.AddHours(-1)})),
            "未设单集时按普通模式，缺页和过期目录不能发放授权");
        Change(2,null,recipe);
        var choice=db.EpisodePostingMode(uid,show,100,1,72,2)!;
        var request=SeriesPartRequest.For(db,uid,selected)!;
        using(var opened=new Store(path))
            check(choice is {Automatic:false}&&choice.Token!=Guid.Empty&&request.Token==choice.Token&&
                opened.EpisodePostingModes(uid).Single()==choice&&opened.SeriesSplitSettings(uid).Length==0&&
                opened.SeriesSplitFor(uid,selected)==recipe&&opened.SeriesSplitFor(uid,Original(3))==null&&
                opened.EpisodePostingModes(uid+1).Length==0&&
                Denied(()=>Change(2,null,alternate))&&Denied(()=>Change(2,choice with{Token=Guid.NewGuid()},null)),
                "仅本集分 P 重启仍有效，不扩大整部或跨账号，旧界面不能覆盖");
        Change(2,choice,alternate);
        var newer=db.EpisodePostingMode(uid,show,100,1,72,2)!;
        check(newer.Token!=choice.Token&&SeriesPartRequest.For(db,uid,selected) is {} updated&&!request.Same(updated)&&
            Denied(()=>Change(2,choice,null)),"修改单集配方吊销旧预制令牌");
        db.SetSeriesSplit(uid,show,100,72,directory,recipe);
        var whole=db.SeriesSplitSettings(uid).Single();
        object session=new();
        try{
            var settled=Original(7);
            var stale=SeriesPartRequest.For(db,uid,settled);
            db.IndexPublished(session,uid,inspection);
            check(db.ReadVerifiedPublished(show,1,7)&&db.ReadVerifiedPublished(show,1,1)&&
                !db.ReadVerifiedPublished(show,1,2),"同一合集的公开单 P 与已有公开稿都算完成，别番同号不影响");
            check(stale!=null&&SeriesPartRequest.For(db,uid,settled)==null&&SeriesPartRequest.For(db,uid,Original(1))==null&&
                SeriesPartRequest.For(db,uid,Original(3))!=null,"整部分 P 只处理缺口，排片后才公开的稿件不再生成分 P 任务");
            db.IndexPublished(session,uid,inspection with{Videos=inspection.Videos.Select(v=>v.Aid==7?
                v with{State=-2,Reason=reason}:v).ToArray()});
            check(!db.ReadVerifiedPublished(show,1,7)&&db.ReadVerifiedPublished(show,1,1),
                "随后退回只恢复这一集的回查资格，其他公开稿仍然完成");
        }finally{Store.ClearPublished(session);}
        check(db.SeriesSplitFor(uid,selected)==alternate&&db.SeriesSplitFor(uid,Original(3))==recipe,
            "单集和整部方案独立，已指定单集使用自己的配方");
        Change(2,newer,null);
        check(db.SeriesSplitSettings(uid).Single()==whole&&db.EpisodePostingModes(uid).Length==0&&
            SeriesPartRequest.For(db,uid,selected)?.Token==whole.Token,"撤销单集不改整部授权，恢复跟随整部");
        db.SetSeriesSplit(uid,show,100,72,directory,null);
        var busy=new NativePost(uid,72,2,Title(2),selected.FreshSha256!,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(busy);
        check(Denied(()=>Change(2,null,recipe))&&db.NativePosts(uid).Single()==busy,"在途稿不可改模式");
        db.AdvancePost(busy,"提交待核");
        check(Denied(()=>Change(2,null,recipe))&&db.EpisodePostingModes(uid).Length==0,"提交待核不会被覆盖成可再次投稿");

        (NativeReview Review,CreatorDirectory Live) Exhaust(int ep,string finalReason,bool published=false){
            NativeReview? prior=null;
            for(int stage=0;stage<=2;stage++){
                long aid=ep*100+stage;
                var claim=new NativePost(uid,72,ep,Title(ep),prior?.Digest??aid.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(claim,prior);
                var post=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",aid,$"BV{aid:D10}",prior,
                    prior==null?null:new(show,100,1,72,ep,prior.Aid,prior.Bvid));
                CreatorDirectory View(int state,string label)=>directory with{Captured=DateTimeOffset.UtcNow,
                    Videos=[..directory.Videos,new(post.Aid,post.Bvid,post.Title,state,label)]};
                if(stage==2&&published)db.ObserveReviews(uid,View(0,"开放浏览"));
                var view=View(-2,stage==2?finalReason:reason);
                db.ObserveReviews(uid,view);
                NativeReview Record()=>db.NativeReviews(uid).Single(r=>r.Aid==aid);
                if(stage==2)return (Record(),view);
                var draft=Record();
                if(draft.AutoSplit!=null||draft.Attempt!=stage||draft.Split!=null)throw new Exception("普通修订中途被改为分 P");
                db.SaveRevision(draft,new(Media("draft"+aid),(aid+10000).ToString("X64"),null!){
                    Source=Media("source"+ep),SourceWidth=1920,SourceHeight=1080},(ep+20000).ToString("X64"));
                prior=Record();
            }
            throw new Exception("未走完普通档位");
        }
        var (row,live)=Exhaust(3,reason);
        db.ObserveReviews(uid,live);
        check(row is {Attempt:2,AutoSplit:{Automatic:true,Recipe.NoTail:true}}&&db.NativeReviews(uid).Contains(row)&&
            db.EffectiveEpisodeSplit(uid,show,100,1,72,3)==null&&db.SeriesSplitSettings(uid).Length==0,
            "仅真实普通末档转本轮分 P，重复观察令牌不变，不污染手动设置与新一轮");
        var originalPost=db.NativePosts(uid).Single(p=>p.Aid==row.Aid);
        bool OriginalEligible(CreatorDirectory current)=>db.NeedsSplitOriginal(db.Shows().Single(),100,1,originalPost,
            row,db.NativeReviews(uid),current);
        check(!db.PostingHolds(uid).Any(h=>h.Aid==row.Aid)&&OriginalEligible(live)&&!OriginalEligible(live with{Pages=2})&&
            !OriginalEligible(live with{Videos=live.Videos.Select(v=>v.Aid!=row.Aid?v:v with{State=-4}).ToArray()}),
            "待自动分 P 不进旧试投名单，原片缺失只凭有效原稿退回授权补原片");
        // Supply only the output of the renderer. Edit registration, all CID
        // readbacks, identity checks and the revision history are the real code.
        var automatic=row.AutoSplit!;
        var proposal=row with{Action=NativeReview.ReplacedAction,Attempt=-1,BeforeRestart=row,RestartAid=row.Aid,
            Input=new(Media("source3"),1920,1080,20003.ToString("X64")),Split=automatic.Recipe,
            SeriesChoice=true,SeriesToken=automatic.Token};
        check(db.CurrentRevisionMode(proposal)&&!db.CurrentRevisionMode(proposal with{Episode=4})&&
            !db.CurrentRevisionMode(proposal with{SeriesToken=Guid.NewGuid()}),
            "自动单集令牌只标识原提交，不可移给其他集或覆盖为另一令牌");
        long[]? previous=null;
        NativeReview Latest()=>db.NativeReviews(uid).Single(x=>x.Aid==row.Aid);
        for(int level=0;level<=3;level++){
            var post=db.NativePosts(uid).Single(x=>x.Aid==row.Aid);
            long[] ids=[700001+level*10,700002+level*10];
            EpisodePart[] parts=ids.Select((n,i)=>new EpisodePart(i+1,"第"+(i+1)+"段",Media("P"+n),
                n.ToString("X64"),i*120,120){EncodedSeconds=120+level*60}).ToArray();
            var ready=proposal with{Output=parts[0].File,Digest=parts[0].Sha256,PartList=JsonSerializer.Serialize(parts)};
            using(var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString())){
                fixture.Open();
                using var change=fixture.CreateCommand();
                change.CommandText="UPDATE native_reviews SET record=$r WHERE uid=$u AND aid=$a";
                change.Parameters.AddWithValue("$r",JsonSerializer.Serialize(ready));
                change.Parameters.AddWithValue("$u",uid);
                change.Parameters.AddWithValue("$a",row.Aid);
                if(change.ExecuteNonQuery()!=1)throw new Exception("模拟分段输出未写入正确的回执");
            }
            var pending=db.BeginOriginalEdit(post,ready,ids[0],previous?[0]??600001,ids,previous);
            var sent=db.FinishOriginalEdit(pending,NativeEditOutcome.Submitted);
            db.ObserveReviews(uid,live with{Captured=DateTimeOffset.UtcNow});
            check(Latest()==sent&&!sent.CanEdit,"第 "+level+" 档提交待核不推进下一档");
            var read=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
                archive=new{mid=uid,aid=post.Aid,bvid=post.Bvid,title=ready.SubmittedTitle,state=-1,state_desc="审核中",
                    tid=27,copyright=1,season_id=post.Collection},
                videos=ids.Select((cid,i)=>new{cid,page=i+1,mid=uid,aid=post.Aid,bvid=post.Bvid})
            }),uid,post with{Title=ready.SubmittedTitle});
            check(db.MatchOriginalEdit(post,sent,read)&&Latest().SeriesRound is {} round&&round.Level==level&&
                round.Token==automatic.Token&&round.AutoSplit==automatic,"第 "+level+" 档全部 CID 回读确认后保留单集授权");
            previous=ids;
            db.ObserveReviews(uid,live with{Captured=DateTimeOffset.UtcNow});
            proposal=Latest();
            if(level==0){
                var local=db.FindReviewMedia(proposal,default);
                db.SetScopePaused("upload","",true);
                check(local!=null&&db.FindReviewMedia(proposal,default)==local&&!db.AuthorizedSeriesRevision(proposal)&&
                    !db.CurrentRevisionMode(proposal)&&!NativeAutoSlot.Preview(db,uid).Any(),
                    "只暂停上传时分 P 退回后的本地出片不被作废，仍不能提交");
                db.SetScopePaused("show",show,true);
                check(db.FindReviewMedia(proposal,default)==null,"整部暂停仍阻止分 P 修订出片");
                db.SetScopePaused("show",show,false);
                db.SetScopePaused("preparation","",true);
                check(db.FindReviewMedia(proposal,default)==null,"暂停准备优先于仅暂停上传");
                db.SetScopePaused("preparation","",false);
                db.SetScopePaused("upload","",false);
                check(db.FindReviewMedia(proposal,default)==local&&db.AuthorizedSeriesRevision(proposal),
                    "恢复上传重新核实原令牌，保留出片依据");
            }
            check(level<3?proposal.NextAttempt==level+1&&db.AuthorizedSeriesRevision(proposal):
                proposal is {Action:NativeReview.Stop,Attempt:3,HadPublicReceipt:false},
                "第 "+level+" 档正式退回，仅末档停本集");
        }
        check(db.SeriesSplitSettings(uid).Length==0&&db.EpisodePostingModes(uid).Length==0&&
            db.NativeSeriesHolds(uid).Length==0&&db.Shows().Single().Upload&&db.PostingHolds(uid).Any(h=>h.Aid==row.Aid),
            "本集自动分 P 全程保持整部普通模式，未生成永久偏好");
        // User-selected fresh episode, no whole-show policy. Exercise the
        // real grant / claim / interrupted checkpoint while keeping HTTP out.
        Change(11,null,recipe);
        var source=Original(11);
        var fresh=SeriesPartRequest.For(db,uid,source)!;
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var permit=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        var nowPublic=inspection with{Captured=DateTimeOffset.UtcNow,
            Videos=[..inspection.Videos,new(11,"BV0000000011",Title(11),0,"开放浏览")],
            Seasons=[new(72,"星港",0,3,[1,7,11],true),inspection.Seasons[1]]};
        var staleTask=new LocalQueueEntry(new(show,11,Media("raw11"),100,DateTime.UtcNow),100,1,72,"星港",
            source.File,source.Title,"新集","简中");
        check(permit.MayPrepareLocal(db,uid,staleTask)&&fresh.Allowed(db,permit),"未公开前可以准备新集和单集分 P");
        try{
            db.IndexPublished(session,uid,nowPublic);
            check(!permit.MayPrepareLocal(db,uid,staleTask)&&!fresh.Allowed(db,permit)&&
                !db.AlreadyPublic(uid+1,source)&&!db.AlreadyPublic(uid,staleTask with{Season=2})&&
                !db.AlreadyPublic(uid,staleTask with{Subject=111})&&!db.AlreadyPublic(uid,staleTask with{Collection=73}),
                "公开后撤回普通出片和单集分 P 准备，不串账号、作品、季和合集");
            foreach(var pending in new[]{source,Original(7)}){
                try{
                    permit.Take(db,uid,pending,new(27,"动画","动画综合"),DateTimeOffset.UtcNow);
                    throw new Exception("已公开的本集又取得投稿位");
                }catch(AlreadyPublicEpisodeException){
                    check(!permit.IsClaiming(72,pending.Episode)&&permit.Accepted==0&&permit.ValidAt(DateTimeOffset.UtcNow),
                        "新集改为公开后领取前跳过，既不停全局也不占额度 · E"+pending.Episode);
                }
            }
        }finally{Store.ClearPublished(session);}
        EpisodePart[] cuts=[
            new(1,"第一段",Media("first"),100001.ToString("X64"),0,120){EncodedSeconds=120},
            new(2,"第二段",Media("second"),100002.ToString("X64"),120,120){EncodedSeconds=120}];
        var upload=source with{Fresh=null,File=cuts[0].File,Parts=cuts,PartOrigins=[source],
            PreparedSeriesToken=fresh.Token,ContinuousReview=(permit,[])};
        var freshClaim=new NativePost(uid,72,11,source.Title,cuts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(freshClaim,multipart:upload);
        var journal=new NativePartJournal(db,freshClaim,cuts);
        journal.Merge(0,880001,"synthetic-p1",false);
        journal.Merge(0,880001,"synthetic-p1",true);
        journal.Refused(1,null);
        var interrupted=db.AdvancePost(freshClaim,"未提交，待复核");
        check(db.ReadPartProgress(interrupted) is {MergedCount:1,Expires:not null,RecheckAt:not null}&&
            Denied(()=>Change(11,db.EpisodePostingMode(uid,show,100,1,72,11),null))&&
            db.NativePosts(uid).Contains(interrupted)&&db.SeriesSplitSettings(uid).Length==0,
            "显式单集分 P 独立绑定合并断点和 406，待复核禁止撤换或挪作普通稿");
        permit.Cancel();
        check(Exhaust(4,reason,true).Review is {Action:NativeReview.Repair,AutoSplit:null,HadPublicReceipt:true},
            "曾经通过仍回基础版，不授予自动分 P");
        check(Exhaust(5,"退回仅自见 · 涉嫌色情").Review is {Action:NativeReview.SexualHold,AutoSplit:null}&&
              Exhaust(6,"退回仅自见 · 版权限制，禁止重投").Review.AutoSplit==null&&
              Exhaust(7,"退回仅自见 · 账号需验证").Review.AutoSplit==null&&
              Exhaust(8,"退回仅自见 · 审核中").Review.AutoSplit==null&&
              Exhaust(9,"退回仅自见 · 稿件中发现问题。").Review.AutoSplit==null&&
              Exhaust(10,"退回仅自见 · 网络异常").Review.AutoSplit==null,
              "涉色情、版权限制、账号验证、审核中、原因不明及网络异常不转单集");
    }
}
