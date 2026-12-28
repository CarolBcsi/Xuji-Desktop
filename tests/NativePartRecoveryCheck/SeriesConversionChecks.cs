using System.Text.Json;
using Xuji.Core;

internal static class SeriesConversionChecks {
    internal static async Task Run(Store db,string quick,string raw,string output,string ff,
        Action<bool,string> check,CancellationToken ct){
        const long uid=927;
        const string reason="退回仅自见 · 稿件中发现问题。";
        using var scanner=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离测试",100000,[],TimeSpan.Zero){Caption="简中"}));
        var start=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
            [new(72,"星港",0,2,[1,3],true)],1);
        var receipt=await LocalEpisodeRender.PrepareAsync(raw,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title="星港",
            output=raw,playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
        var item=NativeLibraryQueue.Build(db,start,uid,ct).Snapshot.Queue.Items.Single();
        var claim=new NativePost(uid,72,2,item.Title,receipt.OutputHash,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim);
        var post=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",22,"BV0000000022");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        bool Current()=>grant.SameScope(db,uid,DateTimeOffset.UtcNow);
        NativeReview Latest()=>db.NativeReviews(uid).Single();
        var recipe=new EpisodeSplit(1,AutoTailKind.Quick){NoTail=true};
        var alternate=EpisodeSplit.DefaultSeries;
        CreatorDirectory State(int state,string label,bool member=false)=>start with{
            Captured=DateTimeOffset.UtcNow,
            Videos=[..start.Videos,new(post.Aid,post.Bvid,post.Title,state,label)],
            Seasons=member?[start.Seasons[0] with{Count=3,Members=[1,post.Aid,3]}]:start.Seasons};
        void Policy(CreatorDirectory directory,EpisodeSplit? split)=>db.SetSeriesSplit(uid,"90312",100,72,directory,split);
        Task<int> Prepare(CreatorDirectory directory,Func<long,int,bool>? available=null)=>
            db.PrepareSeriesReturnsAsync(uid,directory,grant,available??((collection,episode)=>collection==72&&episode==2),
                Current,ct);
        void VerifyStale(NativeReview old,string label){
            var live=Latest();
            check(!db.CurrentRevisionMode(old),label+" · 旧分 P 凭据失效");
            try{
                db.BeginOriginalEdit(post,old,600001,500001,[600001,600002]);
                throw new Exception("已失效的旧稿仍可登记编辑");
            }catch(InvalidDataException){
                check(Latest()==live&&live.PendingEdit==null&&db.NativePosts(uid).Single()==post,
                    label+" · 拒绝发送前登记，原 AID 及旧回执不变");
            }
        }
        async Task<NativeReview> ConvertAndRender(CreatorDirectory directory,NativeReview prior,bool wasPublic){
            check(!db.CurrentRevisionMode(prior)&&!db.ReviewScope(uid,grant,directory,false).Contains((72L,2))&&
                db.ManagedRevision(uid,grant,directory)==null,"名单禁止按普通稿续投 "+prior.Action);
            check(await Prepare(directory)==1,"只转换一条 "+prior.Action+" 回执");
            var converted=Latest();
            check(converted is {Action:NativeReview.ReplacedAction,Attempt:-1,NextAttempt:0,Passed:false,
                SeriesChoice:true,SeriesRound:null,SingleSplit:null,PartList:null,Output:"",Digest:"",PendingEdit:null}&&
                converted.HadPublicReceipt==wasPublic&&converted.SeriesToken==db.SeriesSplitSettings(uid).Single().Token&&
                converted.BeforeRestart==prior&&converted.RestartAid==post.Aid&&converted.Aid==post.Aid&&
                converted.Bvid==post.Bvid&&converted.Title==post.Title&&converted.Split==recipe&&
                converted.Input is {} input&&input.File==raw&&input.Digest==receipt.SourceHash&&db.NativePosts(uid).Single()==post,
                "保留原 AID、BV、历史审核和已公开事实，以原片进入无尾首轮");
            check(db.CurrentRevisionMode(converted)&&!db.CurrentRevisionMode(converted with{SeriesToken=Guid.NewGuid()})&&
                !db.CurrentRevisionMode(converted with{BeforeRestart=prior with{Aid=post.Aid+1}})&&
                !db.CurrentRevisionMode(converted with{BeforeRestart=prior with{Bvid="BV0000000099"}})&&
                db.ReviewCandidates(uid,db.ReviewScope(uid,grant,directory,false)).Contains(converted),
                "只有当前整部授权和原始稿件身份一致的修订可以出片");
            var rendered=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,converted,directory,converted.Tail,null,ct,Current)
                ??throw new Exception("整部首轮转换未出片 "+prior.Action);
            var ready=Latest();
            var queue=db.ManagedRevision(uid,grant,directory);
            check(queue is {Revision:{} revision,Parts:{Length:2} parts}&&revision==ready&&parts[0].Sha256==rendered.Sha256&&
                parts[0].Start==0&&parts[1].Start==60&&parts.All(p=>Math.Abs(p.Duration-p.EncodedSeconds)<0.15)&&
                Math.Abs(parts.Sum(p=>p.Duration)-62)<0.15&&ready.BeforeRestart==prior&&ready.Aid==post.Aid,
                "两 P 仅取原片，无普通尾片，自动队列仍以旧 AID 为编辑目标");
            db.ObserveReviews(uid,directory);
            check(Latest()==ready&&await Prepare(directory)==0&&Latest()==ready&&db.NativePosts(uid).Single()==post,
                "重复退回观察和转换不重新出片、不新建回执 "+post.Stage);
            if(!wasPublic){
                var planned=Store.ReviewParts(ready)!;
                var missing=planned[1].File;
                var parked=Path.Combine(Path.GetDirectoryName(output)!,"模拟分段移走-"+Guid.NewGuid().ToString("N")+".mp4");
                File.Move(missing,parked);
                int Recover()=>db.RequeueMissingRevisions(uid,db.ReviewScope(uid,grant,directory,false),directory,
                    candidate=>Current()&&grant.AllowsReview(candidate),ct);
                using(var lease=NativeTransferLease.Begin(RuntimePaths.Database,uid))
                    check(Recover()==0&&Latest()==ready,"缺少第二 P 仍须等待正在进行的传输释放");
                using(var pin=File.Open(planned[0].File,FileMode.Open,FileAccess.Read,FileShare.None))
                    check(Recover()==0&&Latest()==ready,"同组另一 P 被占用不重排");
                var original=planned[0].File;
                var preserved=parked+".bak";
                File.Move(original,preserved);
                File.Copy(parked,original);
                check(Recover()==0&&Latest()==ready,"缺少一 P 同时另一 P 摘要发生变化，拒绝重排");
                File.Move(original,parked+".other");
                File.Move(preserved,original);
                check(Recover()==1&&Latest()==(ready with{Output="",Digest="",PartList=null,OutputCaption=null,SplitCaption=null})&&
                    db.NativePosts(uid).Single()==post&&MediaEngine.Hash(original)==planned[0].Sha256,
                    "仅解绑明确缺件的整组自动分 P，保留其他分段、授权、原片与回执");
                var pending=Latest();
                var rebuilt=await NativeReviewMedia.RenderAsync(RuntimePaths.Database,pending,directory,pending.Tail,null,ct,Current);
                ready=Latest();
                check(rebuilt!=null&&rebuilt.Output!=original&&Store.ReviewParts(ready) is {Length:2}&&
                    db.ManagedRevision(uid,grant,directory)?.Revision==ready&&ready.BeforeRestart==prior,
                    "同一档分 P 重新出片后可再次进入可执行队列");
            }
            return ready;
        }

        await Task.Delay(10,ct);
        var returned=State(-2,reason);
        db.ObserveReviews(uid,returned);
        var first=Latest();
        check(first is {Action:NativeReview.First,Attempt:0,Split:null}&&db.CurrentRevisionMode(first)&&
            await Prepare(returned)==0,"普通已受理首次退回，未加入整部名单前保持普通模式");
        Policy(returned,recipe);
        var target=returned.Videos.Last();
        CreatorDirectory Change(DirectoryVideo altered)=>returned with{Videos=[..start.Videos,altered]};
        check(await Prepare(Change(target with{Aid=23}))==0&&await Prepare(Change(target with{Bvid="BV0000000023"}))==0&&
            await Prepare(Change(target with{Title=target.Title+"改"}))==0&&await Prepare(Change(target with{State=0}))==0&&
            await Prepare(Change(target with{Reason="退回 · 禁止重投"}))==0&&await Prepare(returned with{Captured=post.Updated})==0&&
            await Prepare(returned with{Pages=2})==0&&await Prepare(returned,(_,_)=>false)==0&&Latest()==first,
            "错 AID、BV、标题、状态、原因、非新快照、缺页和忙碌均不触碰普通回执");
        int observations=0;
        check(await Prepare(returned,(_,_)=>{
            if(++observations==2)Policy(returned,alternate);
            return true;
        })==0&&observations==2&&Latest()==first,"核对原片期间改方案，写入前重验名单并取消旧转换");
        Policy(returned,recipe);
        var ordinary=await ConvertAndRender(returned,first,false);
        Policy(returned,alternate);
        VerifyStale(ordinary,"重新设定整部方案");
        var changed=Latest();
        check(changed.Split==alternate&&changed.Output==""&&changed.PartList==null&&changed.Digest==""&&
            changed.BeforeRestart==first&&db.CurrentRevisionMode(changed),"变更后仅新方案有效，不复用旧成片");
        Policy(returned,recipe);
        VerifyStale(ordinary,"切回相同配方仍需新授权");
        Policy(returned,null);
        VerifyStale(ordinary,"撤销整部名单");
        check(Latest()==first&&db.CurrentRevisionMode(first),"撤销后还原首次退回原始记录");

        // The same original can become public after the prior return. A later
        // rejection can arrive after collection placement has been confirmed.
        db.ObserveReviews(uid,State(0,"开放浏览"));
        post=db.AdvancePost(post,"已公开入集并核序");
        await Task.Delay(10,ct);
        var published=State(0,"开放浏览",true);
        Policy(published,recipe);
        check(await Prepare(published)==0&&Latest() is {Action:NativeReview.Public,Passed:true},"公开原稿不转换");
        var withdrawn=State(-2,reason,true);
        db.ObserveReviews(uid,withdrawn);
        var repair=Latest();
        check(repair is {Action:NativeReview.Repair,HadPublicReceipt:true},"已公开入集稿退回保留公开历史");
        var repaired=await ConvertAndRender(withdrawn,repair,true);
        Policy(withdrawn,alternate);
        VerifyStale(repaired,"曾公开稿改方案");
        check(Latest().Split==alternate&&Latest().BeforeRestart==repair&&db.CurrentRevisionMode(Latest()),
            "已入集阶段也应切换到新分 P 方案");
        Policy(withdrawn,null);
        VerifyStale(repaired,"曾公开稿撤销名单");
        check(Latest()==repair&&db.CurrentRevisionMode(repair),"撤销后恢复原补档与公开记录");
        grant.Cancel();
    }
}
