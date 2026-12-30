using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SeriesRoundChecks {
    internal static async Task Run(Store db,string quick,string raw,string output,string ff,
        Func<string,int,bool,Task> clip,Action<bool,string> check,CancellationToken ct,bool newSplit=false,bool publishedSplit=false){
        const long uid=927;
        void Branch(string name,Action<Store,SqliteConnection> run){
            var path=Path.Combine(RuntimePaths.TestDirectory??throw new InvalidOperationException("仅限隔离测试"),name+".db");
            using var copy=new SqliteConnection("Data Source="+path);
            copy.Open();
            using(var source=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                source.Open();source.BackupDatabase(copy);
            }
            using var isolated=new Store(path);
            run(isolated,copy);
        }
        static void Change(SqliteConnection fixture,string sql,NativeReview? row=null){
            using var cmd=fixture.CreateCommand();
            cmd.CommandText=sql;
            if(row!=null)cmd.Parameters.AddWithValue("$record",JsonSerializer.Serialize(row));
            if(cmd.ExecuteNonQuery()!=1)throw new Exception("隔离回执变更数量不符");
        }
        const string reason="退回仅自见 · 稿件中发现问题。";
        using var scanner=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离测试",100000,[],TimeSpan.Zero){Caption="简中"}));
        var folder=Path.GetDirectoryName(quick)!;
        string longest=Path.Combine(folder,"新长审核.mp4");
        await clip(longest,1100,false);
        var config=AutoTailSettings.Read();
        await AutoTailSettings.SaveAsync(config,config with{Quick=[quick],Second=[longest]},ct);
        var start=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
            [new(72,"星港",0,2,[1,3],true)],1);
        await LocalEpisodeRender.PrepareAsync(raw,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title="星港",output=raw,
            playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
        var recipe=new EpisodeSplit(1,AutoTailKind.Quick){NoTail=true};
        db.SetSeriesSplit(uid,"90312",100,72,start,recipe);
        var item=NativeLibraryQueue.Build(db,start,uid,ct).Snapshot.Queue.Items.Single();
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        var initial=await NativePartRender.RenderFreshAsync(RuntimePaths.Database,uid,item,recipe,null,ct,ct.ThrowIfCancellationRequested);
        check(initial.Length==2&&initial.All(p=>Math.Abs(p.Duration-p.EncodedSeconds)<0.15),"首次按原片分 P，未使用普通成片的尾片");
        grant.Take(db,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);
        var upload=grant.BindSeriesParts(db,uid,item,recipe,initial) with{ContinuousReview=(grant,[])};
        var claim=new NativePost(uid,72,2,item.Title,initial[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim,multipart:upload);
        db.RecordPartCids(claim,initial,[600001,600002]);
        var submitted=db.AdvancePost(claim,"提交待核");
        foreach(bool revoke in new[]{false,true})Branch(revoke?"withdraw":"replace",(copy,_)=>{
            var sentToken=copy.SeriesSplitSettings(uid).Single().Token;
            copy.SetSeriesSplit(uid,"90312",100,72,start,revoke?null:recipe with{NoTail=false});
            check(copy.NativePosts(uid).Single()==submitted,"修改名单保留已发送待核登记");
            var accepted=copy.AdvancePost(submitted,"已受理",22,"BV0000000022");
            if(revoke)copy.SetSeriesSplit(uid,"90312",100,72,start,recipe);
            var view=start with{Captured=DateTimeOffset.UtcNow,Videos=[..start.Videos,
                new(accepted.Aid,accepted.Bvid,accepted.Title,-2,reason)]};
            copy.ObserveReviews(uid,view);
            copy.ObserveReviews(uid,view);
            var held=copy.NativeReviews(uid).Single();
            check(held is {SeriesChoice:true,SeriesRound:null,CanEdit:false,Action:"整部分 P 原片与回执待核"}&&
                held.SeriesToken==sentToken&&held.SeriesToken!=copy.SeriesSplitSettings(uid).Single().Token&&
                !copy.CurrentRevisionMode(held)&&copy.NativePosts(uid).Single()==accepted,
                revoke?"撤销后重加不继承旧令牌，也不降为普通":"待核时改配方只回读，不按新令牌或普通稿重投");
        });
        var original=db.AdvancePost(submitted,"已受理",22,"BV0000000022");
        grant.Cancel();
        var permit=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        bool Current()=>permit.SameScope(db,uid,DateTimeOffset.UtcNow);
        NativeReview Latest()=>db.NativeReviews(uid).Single();
        NativePost Post()=>db.NativePosts(uid).Single();
        CreatorDirectory State(int state,string label)=>start with{Captured=DateTimeOffset.UtcNow,Videos=[..start.Videos,
            new(original.Aid,original.Bvid,Post().Title,state,label)]};
        check(Latest() is {Attempt:0,SeriesRound:{Level:0} round}&&round.Base==recipe&&round.SourceHash==MediaEngine.Hash(raw)&&
            db.PriorSeriesParts(Post(),Latest())?.Length==2,"受理后保存原片、实际分段、两个 CID 和起始档");
        if(publishedSplit){
            db.ObserveReviews(uid,State(0,"开放浏览"));
            var returned=State(-2,reason);
            db.ObserveReviews(uid,returned);
            var repeat=Latest();
            check(repeat.RestartPublishedSplit&&repeat.NextAttempt==0&&repeat.Split==recipe&&db.AuthorizedSeriesRevision(repeat),
                "本次公开后再退回，自动回到原片无尾分 P");
            var result=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,repeat,returned,repeat.Tail,null,ct,Current)
                ??throw new Exception("通过后退回未出片 "+repeat.Summary);
            var prepared=Latest();
            db.ObserveReviews(uid,returned with{Captured=DateTimeOffset.UtcNow});
            check(Latest()==prepared&&prepared.Digest==result.Sha256&&
                Store.ReviewParts(prepared) is {Length:2} made&&made.Select(p=>p.Start).SequenceEqual(initial.Select(p=>p.Start))&&
                made.All(p=>p.UploadedCid==0&&Math.Abs(p.Duration-p.EncodedSeconds)<0.15),
                "两段均不加片尾，保留边界，重复读审核不清除出片");
            var chosen=db.ManagedRevision(uid,permit,returned)??throw new Exception("未进入排片 "+prepared.Summary);
            await SplitSubmissionChecks.Run(db,Post(),chosen,check,ct);
            return;
        }
        db.ObserveReviews(uid,State(-1,"审核中"));
        check(!Latest().CanEdit,"审核中不加档");
        db.ObserveReviews(uid,State(-2,"退回仅自见 · 正在复审中"));
        check(!Latest().CanEdit&&Latest().SeriesRound?.Level==0,"复审中不消耗档位");
        db.ObserveReviews(uid,State(-4,"已锁定"));
        check(!Latest().CanEdit&&Latest().SeriesRound?.Level==0,"锁定不自动重投");
        for(int level=1;level<=3;level++){
            var directory=State(-2,reason);
            db.ObserveReviews(uid,directory);
            var row=Latest();
            check(row is {Action:NativeReview.ReplacedAction,Attempt:-1,Split:{NoTail:false}}&&
                row.SeriesRound?.Level==level-1&&row.NextAttempt==level&&row.Split.Tail==(AutoTailKind)(level-1)&&
                db.AuthorizedSeriesRevision(row)&&db.ReviewCandidates(uid,db.ReviewScope(uid,permit,directory,false)).Contains(row),
                $"普通退回进入分 P 第 {level} 档 · {row.Summary}");
            check(!db.AuthorizedSeriesRevision(row with{Uid=uid+1})&&!db.AuthorizedSeriesRevision(row with{Split=recipe})&&
                db.PriorSeriesParts(Post(),row with{SeriesRound=row.SeriesRound! with{Cids="[600002,600001]"}})==null,
                "换账号、换配方、改旧 CID 顺序均拒绝");
            var rendered=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,row,directory,row.Tail,null,ct,Current)
                ??throw new Exception("自动分 P 加档未出片 "+row.Summary);
            var ready=Latest();
            if(level==1)Branch("replace-material",(copy,_)=>{
                var notice=State(-2,"退回仅自见 · 涉嫌色情");
                copy.ObserveReviews(uid,notice);
                var paused=copy.PostingHolds(uid).Single();
                check(paused is {Episode:2,RequiresManualCheck:true,SeriesEnabled:true,CheckBlock:""}&&
                    paused.AffectedVersion=="分 P · 不加片尾"&&paused.ReviewResult=="涉色情退回"&&
                    paused.Receipt==original&&paused.Policy?.Recipe==recipe&&copy.NativeSeriesHolds(uid).Length==0,
                    "停投名单显示被退回的无尾分 P 原稿，不能错标为待提交的短尾版");
                copy.SetSeriesSplit(uid,"90312",100,72,notice,recipe with{Minutes=2});
                var refreshed=copy.PostingHolds(uid).Single();
                check(refreshed.RequiresManualCheck&&refreshed.Receipt==paused.Receipt&&
                    refreshed.Policy?.Token!=paused.Policy?.Token&&refreshed!=paused&&!copy.NativeReviews(uid).Single().CanEdit,
                    "调整整部分段参数不解除新单集停投，旧核验身份失效");
            });
            if(level==1)Branch("published",(copy,fixture)=>{
                Change(fixture,"UPDATE native_posts SET stage='已公开入集并核序' WHERE aid=22");
                var publicReady=ready with{PreviouslyPublic=true};
                Change(fixture,"UPDATE native_reviews SET record=$record WHERE aid=22",publicReady);
                copy.ObserveReviews(uid,directory);
                copy.ObserveReviews(uid,directory);
                var recovered=copy.NativeReviews(uid).Single();
                check(recovered is {RestartPublishedSplit:true,NextAttempt:0,Split.NoTail:true,Output:"",PartList:null}&&
                    recovered.Input?.File==raw&&recovered.Input.Digest==publicReady.Input?.Digest,
                    "旧版已入集后误备的加长稿撤出本次排片，保留已通过原片绑定并重做基础版");
                var open=State(0,"开放浏览");
                copy.ObserveReviews(uid,open);
                check(copy.NativeReviews(uid).Single() is {Passed:true,Action:NativeReview.Public,Output:"",Input:null},
                    "本人目录真实恢复公开才取消修订");
            });
            db.ObserveReviews(uid,directory);
            check(Latest()==ready&&ready.Digest==rendered.Sha256&&Store.ReviewParts(ready) is {Length:2} videos&&
                videos.All(p=>p.EncodedSeconds>p.Duration+3)&&videos[1].Start==initial[1].Start,
                "重复回查不丢成片，保留两段原片边界，各段只加当前尾片");
            var managed=db.ManagedRevision(uid,permit,directory)??throw new Exception("未进入队列 "+ready.Summary);
            if(newSplit){
                await SplitSubmissionChecks.Run(db,Post(),managed,check,ct);
                return;
            }
            if(level==1)await SeriesReeditChecks.Run(db,directory,Post(),managed,Current,check,ct);
            else{
                var post=Post();
                var old=db.PriorSeriesParts(post,ready)!.Select(p=>p.UploadedCid).ToArray();
                long[] next=[810001+level*10,810002+level*10];
                var pending=db.BeginOriginalEdit(post,ready,next[0],old[0],next,old);
                var sent=db.FinishOriginalEdit(pending,NativeEditOutcome.Submitted);
                db.ObserveReviews(uid,State(-2,reason));
                check(Latest()==sent&&!Latest().CanEdit,"编辑提交待核时不重复加档或上传");
                var read=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
                    archive=new{mid=uid,aid=post.Aid,bvid=post.Bvid,title=ready.SubmittedTitle,state=-1,state_desc="审核中",
                        tid=27,copyright=1,season_id=post.Collection},
                    videos=next.Select((cid,i)=>new{cid,page=i+1,mid=uid,aid=post.Aid,bvid=post.Bvid})
                }),uid,post with{Title=ready.SubmittedTitle});
                check(db.MatchOriginalEdit(post,sent,read),"全部 CID 回读后接受当前档");
            }
            check(Latest().SeriesRound?.Level==level&&Latest().Attempt==level&&Latest().PendingEdit==null&&
                Post().Aid==original.Aid&&Post().Sha256==rendered.Sha256,"每次同稿回读只前进一档");
        }
        Branch("history-gap",(copy,fixture)=>{
            Change(fixture,"DELETE FROM native_edit_history WHERE rowid=(SELECT MIN(rowid) FROM native_edit_history)");
            copy.ObserveReviews(uid,State(-2,reason));
            check(copy.NativeReviews(uid).Single() is {Action:"分 P 历史回执待核",CanEdit:false,HadPublicReceipt:false},
                "旧 CID 链缺一档，不误计末次失败或授予公开补档");
        });
        Branch("history-cid",(copy,fixture)=>{
            using var oldest=fixture.CreateCommand();
            oldest.CommandText="SELECT record FROM native_edit_history ORDER BY rowid LIMIT 1";
            var prior=JsonSerializer.Deserialize<NativeReview>((string)oldest.ExecuteScalar()!)!;
            Change(fixture,"UPDATE native_edit_history SET record=$record WHERE rowid=(SELECT MIN(rowid) FROM native_edit_history)",
                prior with{PreviouslyPublic=true,PendingEdit=prior.PendingEdit! with{BeforePartCids="[600001,600099]"}});
            copy.ObserveReviews(uid,State(-2,reason));
            check(copy.NativeReviews(uid).Single() is {Action:"分 P 历史回执待核",CanEdit:false,HadPublicReceipt:false},
                "早期编辑的第二个旧 CID 不符，不借用历史公开标记也不累计失败");
        });
        Branch("history-public",(copy,fixture)=>{
            using var oldest=fixture.CreateCommand();
            oldest.CommandText="SELECT record FROM native_edit_history ORDER BY rowid LIMIT 1";
            var prior=JsonSerializer.Deserialize<NativeReview>((string)oldest.ExecuteScalar()!)!;
            Change(fixture,"UPDATE native_edit_history SET record=$record WHERE rowid=(SELECT MIN(rowid) FROM native_edit_history)",
                prior with{PreviouslyPublic=true});
            copy.ObserveReviews(uid,State(-2,reason));
            check(copy.NativeReviews(uid).Single() is {PreviouslyPublic:true,NextAttempt:0,Action:NativeReview.ReplacedAction},
                "连续三次同稿编辑，追溯最早公开凭据后最长档回基础版");
        });
        Branch("binding",(copy,fixture)=>{
            var row=copy.NativeReviews(uid).Single();
            Change(fixture,"UPDATE native_reviews SET record=$record WHERE aid=22",
                row with{SeriesRound=row.SeriesRound! with{Subject=101}});
            copy.ObserveReviews(uid,State(-2,reason));
            check(copy.NativeReviews(uid).Single() is {Action:"分 P 名单或绑定待核",CanEdit:false},
                "同合集不同条目不借用旧番末档退回");
        });
        db.ObserveReviews(uid,State(-2,reason));
        var terminal=Latest();
        check(terminal is {Action:NativeReview.Stop,Attempt:3,HadPublicReceipt:false},"从未通过，最长档再退才停本集");
        bool Counted(NativeReview third)=>Store.StopUpload([terminal,terminal with{Episode=4},third with{Episode=7}]);
        check(Counted(terminal)&&!Counted(terminal with{Attempt=2})&&
            !Counted(terminal with{SeriesRound=terminal.SeriesRound! with{Level=2}})&&
            !Counted(terminal with{SeriesRound=null,SeriesChoice=true}),
            "分 P 仅真实末档计入不连续三话，凭据不全与中间档均排除");
        db.ObserveReviews(uid,State(0,"开放浏览"));
        check(Latest() is {Action:NativeReview.Public,HadPublicReceipt:true},"以公开回读纠正旧停投");
        db.ObserveReviews(uid,State(-2,reason));
        var again=Latest();
        check(again.PreviouslyPublic&&again.Split==recipe&&again.NextAttempt==0&&db.AuthorizedSeriesRevision(again)&&
            !Store.StopUpload([again,again with{Episode=4},again with{Episode=6}]),"曾公开，最长退回从无尾初档重来，不计停投");
        db.SetSeriesSplit(uid,"90312",100,72,State(-2,reason),null);
        check(!db.AuthorizedSeriesRevision(again),"移出名单吊销待出片和传输授权");
        db.ObserveReviews(uid,State(-2,reason));
        check(!Latest().CanEdit,"移出后不把已接受分 P 的旧稿当作普通加长");
        permit.Cancel();
    }
}
