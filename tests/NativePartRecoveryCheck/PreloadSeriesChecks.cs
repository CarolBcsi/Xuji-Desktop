using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class PreloadSeriesChecks {
    static async Task VerifyParallelClaims(Store db,NativeAutoSlot permit,SeriesPartRequest request,
        PreparedSeriesParts parts,NativeCategory category,Action<bool,string> check,CancellationToken ct){
        var uid=request.Uid;
        var row=request.Item;
        bool Rejected(Action operation){
            try{operation();return false;}catch(InvalidDataException){return true;}
        }
        int callbacks=0;
        NativeSeriesTransfer Begin()=>permit.StageSeries(db,uid,request,parts,category,()=>callbacks++);
        db.SetScopePaused("upload","",true);
        try{check(Rejected(()=>Begin()),"全局暂停期间保留预制位置，不能占用分 P 传输");}
        finally{db.SetScopePaused("upload","",false);}
        var run=Begin();
        var submission=run.Item with{ContinuousReview=(permit,[])};
        check(permit.IsClaiming(request.Collection,row.Episode)&&permit.OwnsClaim(submission)&&
            !permit.OwnsClaim(submission with{PreparedSeriesToken=Guid.NewGuid()})&&
            !permit.OwnsClaim(submission with{Parts=submission.Parts!.Reverse().ToArray()})&&
            !request.Allowed(db,permit)&&Rejected(()=>Begin())&&
            Rejected(()=>permit.Take(db,uid,row,category,DateTimeOffset.UtcNow)),
            "分 P 绑定原片、整部令牌和完整顺序，重复领取及普通同集互斥");
        var different=row with{Index=31,Episode=31,Fresh=null,Title="普通另一集",File="other.mp4"};
        different=different with{Fresh=row.Fresh! with{Item=different,Digest=new string('A',64),Local=null}};
        permit.Take(db,uid,different,category,DateTimeOffset.UtcNow);
        run.Start();
        var waiting=run.AwaitCommit(ct);
        check(!waiting.IsCompleted&&callbacks==1&&run.Waiting&&!permit.AllowSeriesCommit(run)&&
            permit.IsClaiming(request.Collection,31)&&permit.IsClaiming(request.Collection,row.Episode)&&
            permit.OwnsClaim(different with{ContinuousReview=(permit,[])})&&permit.OwnsClaim(submission),
            "两路可同时传输，普通稿占用最终核对时分 P 不得提交");
        permit.DeferEpisode(db,uid,different,DateTimeOffset.UtcNow,TimeSpan.Zero);
        check(!permit.IsClaiming(request.Collection,31)&&permit.AllowSeriesCommit(run)&&
            !permit.AllowSeriesCommit(run)&&Rejected(()=>permit.Take(db,uid,different,category,DateTimeOffset.UtcNow)),
            "释放普通稿后分 P 仅获一次最终核对，提交中不能穿插新的普通稿");
        await waiting;
        permit.EndSeries(run);
        var second=Begin();
        permit.EndSeries(run);
        second.Start();
        var canceled=second.AwaitCommit(ct);
        check(permit.IsClaiming(request.Collection,row.Episode)&&second.Waiting,
            "上轮重复清理不能释放新领取");
        permit.EndSeries(second);
        try{await canceled;throw new Exception("错误释放取消的提交");}catch(OperationCanceledException){}
        check(!permit.OwnsClaim(submission)&&!permit.AllowSeriesCommit(second)&&permit.Accepted==0&&
            !permit.IsClaiming(request.Collection,row.Episode)&&db.NativePosts(uid).Length==0,
            "传输等待取消不发稿、不伪造受理、不占后续任务");
    }
    internal static async Task Run(Store db,string quick,string raw,string output,string ff,
        Action<bool,string> check,CancellationToken ct){
        const long uid=927;
        using var scanner=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离预制测试",100000,[],TimeSpan.Zero){Caption="简中"}));
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
            [new(72,"星港",0,2,[1,3],true)],1);
        await LocalEpisodeRender.PrepareAsync(raw,output,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title="星港",output=raw,
            playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
        var recipe=new EpisodeSplit(0,AutoTailKind.Quick){Seconds=2,NoTail=true};
        db.SetSeriesSplit(uid,"90312",100,72,data,recipe);
        var item=NativeLibraryQueue.Build(db,data,uid,ct).Snapshot.Queue.Items.Single();
        var first=SeriesPartRequest.For(db,uid,item)!;
        db.SetSeriesSplit(uid,"90312",100,72,data,null);
        db.SetSeriesSplit(uid,"90312",100,72,data,recipe);
        var request=SeriesPartRequest.For(db,uid,item)!;
        check(first.Recipe==request.Recipe&&!first.Same(request)&&SeriesPartRequest.For(db,uid+1,item)==null,
            "同配方重新授权更换令牌，不能复用旧批次或跨账号领取");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var category=new NativeCategory(1,"动画","动画");
        var permit=NativeAutoSlot.Arm(db,uid,category,true,DateTimeOffset.UtcNow,true);
        check(!first.Allowed(db,permit)&&request.Allowed(db,permit)&&item.Fresh!.Verify(ct),
            "新集原片与普通成片凭据、追踪范围和新名单相符");
        check(PreparedSeriesParts.Fits(1024,4096,RunTailBuffer.Reserve+10240)&&
            !PreparedSeriesParts.Fits(1024,4096,RunTailBuffer.Reserve+10239)&&
            !PreparedSeriesParts.Fits(long.MaxValue,long.MaxValue,long.MaxValue),
            "输出空间预留、重复尾片预算和极值保护");
        async Task<PreparedSeriesParts> Prepare(){
            var batch=new PreparedSeriesParts(request,permit.PreparedSeries);
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(!request.Allowed(db,permit))throw new InvalidDataException("授权已变化");
            }
            await NativePartRender.RenderFreshAsync(RuntimePaths.Database,uid,item,recipe,null,ct,Guard,batch);
            return batch;
        }
        db.SetScopePaused("upload","",true);
        check(request.Allowed(db,permit)&&!permit.SameScope(db,uid,DateTimeOffset.UtcNow),
            "用户仅暂停投稿时仍可预制，但不能领取");
        var paused=NativeLibraryQueue.BuildForPreparation(db,data,uid,permit,ct).Snapshot;
        var pick=CreatorSelection.PickForPreparation(permit,uid,paused.Queue,paused.Titles.Plans,paused.Titles.History,
            DateTimeOffset.Now,directory:data,cancellation:ct,byCollection:NativeAlias.Index(db,data),receipts:db.NativePosts(uid));
        check(pick.Next is {} selected&&SeriesPartRequest.For(db,uid,selected) is {} pendingRequest&&request.Same(pendingRequest)&&
            !item.Fresh!.Verify(ct)&&!item.Fresh.VerifyForPreparation(permit,uid+1,ct)&&
            NativeLibraryQueue.Build(db,data,uid,ct).Snapshot.Queue.Items.Length==0,
            "暂停新投稿后重新扫描分 P 仍能核验同一原片、成片与令牌，正式提交和跨账号核验仍被拦截");
        var abandoned=await Prepare();
        db.SetScopePaused("upload","",false);
        var unused=abandoned.Parts;
        var keep=Path.Combine(Path.GetDirectoryName(unused[0].File)!,"保留用户文件.txt");
        File.WriteAllText(keep,"保留");
        using var unrelated=new SeriesPartBuffer();
        check(!unrelated.Offer(abandoned)&&permit.PreparedSeries.Offer(abandoned)&&!permit.PreparedSeries.Empty,
            "不可跨全流程授权交接，提交前只有一个预制位置");
        permit.PreparedSeries.Retain([]);
        check(permit.PreparedSeries.Empty&&unused.All(p=>!File.Exists(p.File))&&File.Exists(keep)&&File.Exists(raw)&&File.Exists(output),
            "移出未领预制只清理本次生成的 P 文件，其他文件和原片均保留");
        var stale=permit;
        stale.Cancel();
        permit=NativeAutoSlot.Arm(db,uid,category,true,DateTimeOffset.UtcNow,true);
        var later=await Prepare();
        var nextFiles=later.Parts;
        var earlier=request with{Item=item with{Episode=1}};
        check(permit.PreparedSeries.Offer(later)&&permit.PreparedSeries.YieldToEarlierResume(request,earlier,"once")&&
            nextFiles.All(p=>!File.Exists(p.File))&&File.Exists(raw)&&File.Exists(output),
            "较晚的未领取缓存为排序更早的续传腾位，只清理本次生成的分段");
        var ready=await Prepare();
        var completed=ready.Parts;
        check(completed.Length==2&&completed.All(p=>p.UploadedCid==0&&p.Sha256==MediaEngine.Hash(p.File)&&
            Math.Abs(p.EncodedSeconds-p.Duration)<0.2)&&!stale.PreparedSeries.Offer(ready)&&permit.PreparedSeries.Offer(ready)&&
            !permit.PreparedSeries.YieldToEarlierResume(request,earlier,"once")&&
            !permit.PreparedSeries.Offer(ready)&&!permit.IsClaiming(72,2)&&db.NativePosts(uid).Length==0&&
            permit.Accepted==0,"原片无尾两 P 完整核验，未消费上传名额或写入稿件与 CID");
        var rebuilt=item with{Index=item.Index+1,Fresh=null};
        rebuilt=rebuilt with{Fresh=item.Fresh! with{Item=rebuilt}};
        var refreshed=SeriesPartRequest.For(db,uid,rebuilt)!;
        check(permit.PreparedSeries.Take(first)==null&&permit.PreparedSeries.Has(refreshed)&&
            !request.Same(request with{Item=item with{Title="另一集"}}),"重排不影响复用，旧令牌和标题变化不可领取");
        using var actual=permit.PreparedSeries.Take(refreshed)!;
        string held=raw+".隔离复核";
        File.Move(raw,held);
        try{check(!await actual.VerifyAsync(db,refreshed,ct),"切片完成后原片丢失，仍不能领取");}
        finally{File.Move(held,raw);}
        check(ReferenceEquals(ready,actual)&&permit.PreparedSeries.Take(refreshed)==null&&
            await actual.VerifyAsync(db,refreshed,ct),"在当前队列项复查原片与设置，单次取出不重编码");
        await VerifyParallelClaims(db,permit,refreshed,actual,category,check,ct);
        permit.Take(db,uid,rebuilt,category,DateTimeOffset.UtcNow);
        try{permit.BindSeriesParts(db,uid,rebuilt,recipe,actual.Parts,first.Token);throw new Exception("错误旧令牌");}
        catch(InvalidDataException){}
        var bound=permit.BindSeriesParts(db,uid,rebuilt,recipe,actual.Parts,refreshed.Token);
        var upload=bound with{ContinuousReview=(permit,[])};
        check(permit.OwnsClaim(upload)&&upload.PreparedSeriesToken==request.Token&&
            upload.File==completed[0].File&&ReferenceEquals(upload.PartOrigins!.Single(),rebuilt),
            "绑定当前领取项、实际首 P 与当前令牌");
        var post=new NativePost(uid,72,2,item.Title,completed[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
        using(var lease=NativeTransferLease.Begin(RuntimePaths.Database,uid))
            db.ClaimPost(post,multipart:upload,lease:lease);
        actual.HandOff();
        check(!permit.PreparedSeries.Offer(actual),"交给传输的分段不可退回预制位置");
        var journal=new NativePartJournal(db,post,completed);
        journal.Merge(0,45321,"first-media",false);
        journal.Merge(0,45321,"first-media",true);
        journal.Refused(1,null);
        actual.Dispose();
        permit.Cancel();
        permit=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        using var session=new NativeCreator();
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(session,new NativeIdentity(uid,"本地测试"));
        typeof(NativeCreator).GetProperty("MemberChecks",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(session,(1,0));
        int Recover(NativeAutoSlot? active){
            var fresh=data with{Captured=DateTimeOffset.UtcNow};
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(session,fresh);
            return db.RecoverUnsubmitted(session,uid,fresh,active);
        }
        void Fixture(string sql){
            using var local=new SqliteConnection("Data Source="+RuntimePaths.Database);
            local.Open();
            using var command=local.CreateCommand();
            command.CommandText=sql;
            check(command.ExecuteNonQuery()==1,"调整隔离回归样本");
        }
        // Simulate termination after the refusal and before the normal
        // interruption handler. The independently recorded prefix survives.
        check(db.MarkInterruptedTransfers(session,session.Account!,permit,()=>true,ct)==0,
            "本进程传输不可按冷启动接管");
        Fixture($"UPDATE native_transfer_owner SET session='{Guid.NewGuid():N}' WHERE uid=927 AND season=72 AND ep=2");
        check(db.MarkInterruptedTransfers(session,session.Account!,permit,()=>true,ct)==1,
            "独占且重新授权后，仅上一进程的同集分 P 占位转为待复核");
        var pending=db.NativePosts(uid).Single();
        check(pending.Stage=="未提交，待复核"&&Recover(permit)==0&&db.PartRefusalUntil(pending)>DateTimeOffset.UtcNow&&
            db.FindSeriesContinuation(request)==null&&db.ReadySeriesContinuations(uid).Count==0,
            "预上传明确拒绝，分段等待期和未清占位均受保护");
        Fixture("UPDATE native_part_refusal SET due=0 WHERE uid=927 AND season=72 AND ep=2");
        check(Recover(null)==0&&db.NativePosts(uid).Single()==pending&&Recover(permit)==1&&Recover(permit)==0,
            "重启只读同步不能释放整部稿，连续授权且全量目录无同集才释放一次");
        var hint=db.FindSeriesContinuation(request)!;
        check(db.ReadySeriesContinuations(uid).SetEquals([(72L,2)])&&db.ReadySeriesContinuations(uid+1).Count==0&&
            hint.Expires>hint.Claimed&&hint.Due(hint.Expires.AddMinutes(-30),[],request)&&
            !hint.Due(hint.Expires.AddMinutes(-31),[],request)&&!hint.Due(hint.Expires,[],request),
            "到期时间取自当前账号真实断点，三十分钟兜底且不可延长");
        check(hint?.Manifest!=null&&db.MatchesSeriesContinuation(request,hint,completed)&&
            !db.MatchesSeriesContinuation(first,hint,completed)&&
            !db.MatchesSeriesContinuation(request,hint,[completed[0],completed[1] with{EncodedSeconds=1.5}]),
            "旧策略令牌或未上传尾段实测时长变化均不可续接");
        using(var reused=await Prepare())
            check(reused.Parts.SequenceEqual(completed)&&await reused.VerifyAsync(db,request,ct)&&
                permit.PreparedSeries.Offer(reused)&&permit.PreparedSeries.BorrowedParts(first)==null&&
                permit.PreparedSeries.BorrowedParts(request) is {} pinned&&db.MatchesSeriesContinuation(request,hint!,pinned)&&
                ReferenceEquals(permit.PreparedSeries.Take(request),reused)&&permit.PreparedSeries.BorrowedParts(request)==null,
                "新版本沿用完整清单与原文件，提位复核不消耗断点，旧令牌和已领任务无效");
        check(completed.All(p=>File.Exists(p.File)),"取消续传预制保留既有文件");
        Fixture("DELETE FROM native_series_resume_manifest WHERE uid=927 AND season=72 AND ep=2");
        using var legacy=await Prepare();
        check(legacy.Parts.SequenceEqual(completed)&&await legacy.VerifyAsync(db,request,ct),
            "旧版已释放清单仍须完整重建全部 P 并通过历史加密凭据");
        permit.Take(db,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);
        var retried=permit.BindSeriesParts(db,uid,item,recipe,legacy.Parts,request.Token) with{ContinuousReview=(permit,[])};
        var retry=post with{Updated=DateTimeOffset.UtcNow};
        db.ClaimPost(retry,multipart:retried);
        legacy.HandOff();
        var resumed=new NativePartJournal(db,retry,legacy.Parts);
        List<long> ids=[];
        var media=new string[2];
        check(resumed.Restore(ids,media)==1&&ids.Single()==45321&&media[0]=="first-media"&&
            db.TakeMergedPrefix(retry,legacy.Parts)==null,"完整核验与重新领取后只接续已合并前缀一次");
        db.AdvancePost(retry,"提交待核");
        permit.Cancel();
        var reopened=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        check(Recover(reopened)==0&&!request.Allowed(db,reopened)&&completed.All(p=>File.Exists(p.File))&&db.NativePosts(uid).Single().Stage=="提交待核",
            "重开后待核稿不预制、不重复领取，已交接分 P 证据保留");
        NativePost Ordinary(int ep){
            var candidate=new NativePost(uid,73,ep,"普通"+ep,ep.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(candidate);
            var sent=db.AdvancePost(candidate,"提交待核");
            return db.AdvancePost(sent,"已受理",ep+500,"BV"+ep.ToString("D10"));
        }
        var one=Ordinary(4);
        check(db.OrdinaryAcceptances(uid,[]).SequenceEqual([one])&&
            !hint!.Due(DateTimeOffset.UtcNow,db.OrdinaryAcceptances(uid,[one]),request),"同一真实受理只算一次，待核稿无效");
        var two=Ordinary(5);
        check(hint!.Due(DateTimeOffset.UtcNow,db.OrdinaryAcceptances(uid,[]),request),
            "重启场景仍可识别两条已受理的普通稿");
        db.AdvancePost(one,"等待排序");
        check(db.OrdinaryAcceptances(uid,[]).SequenceEqual([two])&&
            hint.Due(DateTimeOffset.UtcNow,db.OrdinaryAcceptances(uid,[one]),request),
            "入集更新时间不冒充受理，保留当前流程中的原始受理证据");
        reopened.Cancel();
    }
}
