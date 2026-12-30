using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请设置 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Unsubmitted-").FullName;
RuntimePaths.TestDirectory=root;
var path=RuntimePaths.Database;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
const long user=99;
static string Title(int ep)=>$"第{ep}话『星港』【简中字幕】";
static NativePost Claim(Store db,int ep,long uid=user){
    var post=new NativePost(uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(post);
    return post;
}
static NativePost Multi(Store db,int head,bool split=false){
    CreatorQueueItem Origin(int ep){
        var item=new CreatorQueueItem(ep,"72","星港",ep,Title(ep),Path.Combine(RuntimePaths.Data,ep+".mp4"),
            "done","pending",false,false,false,false,null,true);
        return item with{Fresh=new(RuntimePaths.Database,"90312",100,1,0,0,ep.ToString("X64"),item,"简中")};
    }
    var a=Origin(head);
    var b=Origin(head+1);
    EpisodePart[] parts=split?
        [new(1,"第一段",a.File,(head+100).ToString("X64"),0,10),new(2,"第二段",b.File,(head+101).ToString("X64"),10,10)]:
        [new(1,$"第 {head} 话",a.File,a.FreshSha256!,0,0),new(2,$"第 {head+1} 话",b.File,b.FreshSha256!,0,0)];
    var item=a with{Fresh=null,Title=split?a.Title:a.Title+"【合辑 · 共2P】",Parts=parts,PartOrigins=split?[a]:[a,b]};
    var post=new NativePost(user,72,head,item.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(post,multipart:item);
    return post;
}
try{
    if(args.SequenceEqual(["--bound-prefix"])){
        await BoundPrefixChecks.Run(Path.Combine(root,"bound-prefix.db"),Check);
        return;
    }
    await DeletedReceiptChecks.LockReview(Path.Combine(root,"lock-review.db"),Check);
    if(args.SequenceEqual(["--lock-review"]))return;
    await DeletedReceiptChecks.SplitRevisionRecovery(Path.Combine(root,"split-revision.db"),Check);
    if(args.SequenceEqual(["--split-revision"]))return;
    EpisodeModeChecks.Run(Path.Combine(root,"episode-modes.db"),Check);
    SeriesPolicyChecks.Run(Path.Combine(root,"series-policy.db"),Check);
    await BoundPrefixChecks.Run(Path.Combine(root,"bound-prefix.db"),Check);
    await PriorityTransferChecks.Run(Path.Combine(root,"priority-in-flight.db"),Check);
    await DeletedReceiptChecks.Run(Path.Combine(root,"removed.db"),Check);
    NativePost first;
    using(var seed=new Store(path)){
        seed.UpsertLibraryShow("90312","星港","星港",[],"72");
        seed.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        seed.BindBangumi("90312",100);
        foreach(var flag in new[]{"tracking","download","upload"})seed.SetPermission("90312",flag,true);
        first=seed.AdvancePost(Claim(seed,12),"未提交，待复核");
        seed.AdvancePost(Claim(seed,12,100),"未提交，待复核");
        Claim(seed,13);
        seed.AdvancePost(Claim(seed,14),"提交待核");
        seed.AdvancePost(Claim(seed,15),"已受理",15,"BV0000000015");
        seed.AdvancePost(Claim(seed,16),"未提交，待复核",16,"BV0000000016");
    }
    SqliteConnection.ClearAllPools();
    using var fixture=new DirectoryFixture();
    using var active=new NativeCreator(fixture,fixture);
    typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(active,new NativeIdentity(user,"本地测试"));
    var snapshot=await active.Sync(null,default);
    using var db=new Store(path);
    db.ObserveReviews(user,snapshot);
    int Recover(CreatorDirectory data,long uid=user,NativeAutoSlot? slot=null){
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(active,data);
        return db.RecoverUnsubmitted(active,uid,data,slot);
    }
    int Events()=>db.Events().Count(x=>x.Kind=="NATIVE_TRANSFER_RECOVERED");
    var splitMember=snapshot with{Videos=[snapshot.Videos[0] with{Title="『星港！』第3话【中文字幕】"}]};
    string? Extra(CreatorDirectory data)=>db.VerifiedSplitTemplate(["星港"],NativeAlias.Index(db,data),
        data,data.Seasons.Single(),"『星港!』第2话【中文字幕】",2);
    Check(Extra(splitMember)=="星港!"&&Extra(snapshot)==null&&
        Extra(splitMember with{Videos=[splitMember.Videos[0] with{State=-4}]})==null&&
        Extra(splitMember with{Videos=[splitMember.Videos[0] with{Title="『星港！』第2话【中文字幕】"}]})==null,
        "单集分 P 旧别名仅接受同合集另一公开集的完整模板，拒绝同集、非公开或模板不同");
    var splitChoice=new FreshSingleSplit(new(user,72,"90312",100,"星港","停投",DateTimeOffset.UtcNow,0),
        1,new("90312",2,"fixture",1000,DateTime.UtcNow),2.ToString("X64"),new(1,AutoTailKind.First),Guid.NewGuid());
    var probeItem=new CreatorQueueItem(0,"72","星港",2,"『星港！』第2话【中文字幕】","fixture","done","pending",
        false,false,false,false,null,true);
    var splitIndex=NativeAlias.Index(db,splitMember);
    string? RecoverAlias(CreatorDirectory data,string badge)=>db.SelectedSplitAlias(["星港"],splitIndex,
        data,data.Seasons.Single(),$"『星港!』第2话【{badge}】",2);
    Check(RecoverAlias(splitMember,"简中字幕")=="星港!"&&RecoverAlias(splitMember,"繁中字幕")=="星港!"&&
        RecoverAlias(splitMember,"字幕未知")==null&&
        RecoverAlias(splitMember with{Videos=[splitMember.Videos[0] with{State=-4}]},"简中字幕")==null&&
        RecoverAlias(splitMember with{Videos=[splitMember.Videos[0] with{Title="『星港！』第3话【繁中字幕】"}]},"简中字幕")==null,
        "指定分 P 中断恢复允许同模板通用字幕升级，拒绝异语、未公开和未知标签");
    var otherSplit=splitMember with{Videos=[..splitMember.Videos,new(1024,"BV0000001024","第2话『星港！』【繁中字幕】",-30,"")]};
    Check(db.CheckSelectedSplit(splitMember,probeItem,splitIndex,splitChoice).Action=="已匹配"&&
        db.CheckSelectedSplit(splitMember,probeItem with{Title="『星港！』第2话【简中字幕】"},splitIndex,splitChoice).Action=="已匹配"&&
        db.CheckSelectedSplit(splitMember,probeItem,splitIndex,splitChoice with{Token=Guid.Empty}).Action!="已匹配"&&
        db.CheckSelectedSplit(otherSplit,probeItem,splitIndex,splitChoice).Action!="已匹配"&&
        db.CheckSelectedSplit(otherSplit,probeItem with{Title="『星港』第2话【简中字幕】"},splitIndex,splitChoice).Action!="已匹配"&&
        !splitIndex["72"].Contains("星港!"),"指定分 P 仅以独立成员证明的旧名加严防重，拒绝失效选择与合集外的异序同集，不改通用别名");
    var before=db.NativePosts(user);
    Check(Recover(snapshot,100)==0&&db.NativePosts(100).Length==1,"当前登录与占位账号不同，保留该账号回执");
    Check(db.RecoverUnsubmitted(active,user,snapshot with{})==0,"相同内容的旧快照不替代当前同步对象");
    Check(Recover(snapshot with{Captured=first.Updated})==0&&
        Recover(snapshot with{Captured=DateTimeOffset.UtcNow.AddMinutes(-41)})==0,"采集早于失败或已过期时保留");
    var season=snapshot.Seasons.Single();
    Check(Recover(snapshot with{Pages=2})==0&&Recover(snapshot with{Seasons=[season with{Complete=false}]})==0&&
        Recover(snapshot with{Seasons=[season with{Members=[2]}]})==0,"缺页、缺成员或合集未核实时保留");
    Check(Recover(snapshot with{Seasons=[season with{Title="星港第二季"}]})==0&&
        Recover(snapshot with{Seasons=[season with{State=-1}]})==0,"合集改名或不可用时保留");
    CreatorDirectory Duplicate(int ep,int state)=>snapshot with{
        Videos=[..snapshot.Videos,new(2,"BV0000000002",$"第 {ep} 集【星港】【繁中字幕】",state,"")]};
    Check(new[]{0,-2,-4,-30,-60}.All(state=>Recover(Duplicate(12,state))==0),
        "合集外同番同集即使标题不同、未公开或已退回也不释放");
    var grant=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow);
    db.SetPermission("90312","upload",false);
    Check(Recover(snapshot)==0&&Recover(snapshot,user,grant)==0,"关闭上传或授权范围变化时保留");
    db.SetPermission("90312","upload",true);
    grant.Cancel();
    Check(Recover(snapshot,user,grant)==0&&db.NativePosts(user).SequenceEqual(before)&&Events()==0,
        "本次授权已取消时不释放，不写恢复事件");
    var ready=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow);
    Check(Recover(snapshot,user,ready)==1&&!db.NativePosts(user).Contains(first)&&Events()==1,
        "重启后完整复核无重复，释放未发起最终提交的首投占位");
    Check(db.NativePosts(user).SequenceEqual(before.Where(p=>p!=first))&&db.NativePosts(100).Length==1,
        "保留传输中、提交待核、已受理、异常含稿号及其他账号占位");
    Check(Recover(snapshot)==0&&Events()==1,"重复核对不再释放或记事件");
    var retry=Claim(db,12);
    Check(db.NativePosts(user).Contains(retry),"原成片能够重新领取");
    var grouped=db.AdvancePost(Multi(db,20),"未提交，待复核");
    var uncertain=db.AdvancePost(Multi(db,22),"提交待核");
    Check(Recover(snapshot)==0&&db.PartCoverage(user).Contains((72L,21)),"读取目录后发生的中断留到下一次同步");
    snapshot=await active.Sync(null,default);
    Check(Recover(Duplicate(21,-30))==0&&db.NativePosts(user).Contains(grouped)&&
        db.PartCoverage(user).Contains((72L,21)),"合辑非首集有同集候选，整组保留");
    Check(Recover(snapshot)==1&&!db.NativePosts(user).Contains(grouped)&&db.PostedParts(grouped).Count==0&&
        !db.PartCoverage(user).Contains((72L,21)),"合辑每一集均核实无冲突后同时释放首集和非首集");
    Check(db.NativePosts(user).Contains(uncertain)&&db.PartCoverage(user).Contains((72L,23)),
        "最终提交结果未知的另一组仍完整防重");
    var split=db.AdvancePost(Multi(db,30,true),"未提交，待复核");
    snapshot=await active.Sync(null,default);
    Check(Recover(snapshot)==1&&!db.NativePosts(user).Contains(split)&&db.PostedParts(split).Count==0,
        "单集分段只检查本集并释放分段清单");
    using var scratch=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
    scratch.Open();
    void Sql(string text){
        using var command=scratch.CreateCommand();
        command.CommandText=text;
        command.ExecuteNonQuery();
    }
    var interrupted=db.AdvancePost(Multi(db,40),"未提交，待复核");
    var foreign=db.AdvancePost(Claim(db,50),"未提交，待复核");
    var held=db.AdvancePost(Claim(db,51),"未提交，待复核");
    var conflict=db.AdvancePost(Claim(db,52),"未提交，待复核");
    snapshot=await active.Sync(null,default);
    Sql("""
        UPDATE native_posts SET title='第50话【海岸】' WHERE ep=50;
        UPDATE native_part_manifest SET episodes='[40]' WHERE head=40;
        INSERT INTO review_blocks VALUES('90312','星港',1,51,'本集停投','2026-01-01T00:00:00.0000000+00:00');
        INSERT INTO native_reviews(uid,season,ep,aid,record) VALUES(99,72,52,52,
            '{"Uid":99,"Collection":72,"Episode":52,"Aid":52,"Bvid":"BV0000000052","Title":"第52话【星港】","Attempt":0,"Passed":false,"Action":"本集停投","Reason":""}');
        """);
    Check(Recover(snapshot)==0&&db.NativePosts(user).Contains(interrupted)&&
        db.NativePosts(user).Any(x=>x.Episode==foreign.Episode)&&db.NativePosts(user).Contains(held)&&
        db.NativePosts(user).Contains(conflict),"番名不符、合辑集号不全、本地复核或已有停投记录一律保留");
    Sql("""
        UPDATE native_part_manifest SET episodes='[40,41]' WHERE head=40;
        CREATE TRIGGER stop_recovery BEFORE INSERT ON events WHEN NEW.kind='NATIVE_TRANSFER_RECOVERED'
        BEGIN SELECT RAISE(ABORT,'synthetic failure'); END;
        """);
    try{Recover(snapshot);throw new Exception("恢复事件未尝试写入");}
    catch(SqliteException ex)when(ex.SqliteErrorCode==19){
        Check(db.NativePosts(user).Contains(interrupted)&&db.PartCoverage(user).Contains((72L,41)),
            "记录恢复事件失败时回滚首集和所有分 P 占位");
    }
    Sql("DROP TRIGGER stop_recovery");
    var outcomes=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>{
        using var other=new Store(path);
        return other.RecoverUnsubmitted(active,user,snapshot);
    })));
    Check(outcomes.Sum()==1&&outcomes.Count(n=>n==1)==1&&!db.NativePosts(user).Contains(interrupted)&&
        !db.PartCoverage(user).Contains((72L,41)),"并发核对只释放同一条一次");

    // Reconstruct both pre-route and route-aware versions of the final-add
    // failure event. The refusal, not elapsed time or absence, is the proof.
    void Legacy(int ep,string route="",bool paused=false,int subject=100,int delay=1,int account=99,int code=137022){
        var time=DateTimeOffset.UtcNow.AddDays(-2);
        string prefix=$"传输与平台提交，先查回执 · Bangumi {subject} · 第 {ep} 集 · ";
        string detail=prefix+route+$"平台返回 {code} · InvalidDataException · NativeCreator.Data";
        Sql($"""
            INSERT INTO native_posts VALUES(99,72,{ep},'{Title(ep)}','{ep:X64}',0,'','提交待核','{time:O}');
            INSERT INTO events(at,kind,detail) VALUES('{time.AddMinutes(-1):O}','NATIVE_RESERVED','{account} · 72 E{ep}');
            INSERT INTO events(at,kind,detail) VALUES('{time.AddTicks(50):O}','NATIVE_STATE','72 E{ep} · 提交待核');
            """);
        if(paused)Sql($"""
            INSERT INTO events(at,kind,detail) VALUES('{time:O}','STOP','已停止离线演练；旧回调代次失效');
            INSERT INTO events(at,kind,detail) VALUES('{time:O}','DISPATCH_SETTING','正常自动 · 常规顺序');
            """);
        Sql($"INSERT INTO events(at,kind,detail) VALUES('{time.AddSeconds(delay):O}','{(paused?"CREATOR_PAUSE":"CREATOR_DEFERRED")}','{detail}')");
    }
    Legacy(61,paused:true);
    Legacy(62);
    Legacy(63,"API /x/vu/web/add/v3 · ");
    Legacy(64,"API /x/vu/web/edit · ");
    Legacy(65,subject:999);
    Legacy(66,account:100);
    Legacy(67,delay:60);
    Legacy(68,code:10000);
    Legacy(69);
    bool Exists(int ep)=>db.NativePosts(user).Any(p=>p.Episode==ep&&p.Collection==72);
    Check(Recover(Duplicate(69,-30))==3&&Enumerable.Range(61,3).All(ep=>!Exists(ep))&&
        Enumerable.Range(64,6).All(Exists),"旧版明确频率拒绝的三种回执可恢复，错接口、番组、账号、时间、代码或已有待审稿不释放");
    Check(Recover(snapshot)==1&&!Exists(69)&&Exists(14)&&Exists(22),"完整回读后只释放确证拒绝，未知提交继续防重");

    var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
        .CreateDelegate<Func<JsonElement,string,JsonElement>>();
    Exception Frequency(string endpoint="/x/vu/web/add/v3"){
        try{parse(JsonSerializer.SerializeToElement(new{code=121212,message="当前投稿频率受限"}),endpoint);}
        catch(InvalidDataException ex){return ex;}
        throw new Exception("应收到平台频率限制");
    }
    var pending=db.AdvancePost(Multi(db,70,true),"提交待核");
    db.RecordSubmissionFrequencyRefusal(pending,new TimeoutException("投稿频率受限"));
    db.RecordSubmissionFrequencyRefusal(pending,Frequency("/x/vu/web/edit"));
    db.RecordSubmissionFrequencyRefusal(pending with{Updated=pending.Updated.AddTicks(1)},Frequency());
    Check(!db.PostingHoldActive(user,DateTimeOffset.UtcNow)&&Exists(70),"网络超时、其他接口和过期回调均不认领待核稿");
    db.RecordSubmissionFrequencyRefusal(pending,Frequency());
    snapshot=await active.Sync(null,default);
    Check(db.SubmissionFrequencyUntil(user,DateTimeOffset.UtcNow)>DateTimeOffset.UtcNow.AddHours(23)&&
        db.UploadQuotaUntil(user,DateTimeOffset.UtcNow)==null&&Recover(snapshot)==0&&Exists(70),
        "代码变化按真实频率提示识别，保留待核，24 小时内不放行且不标成每日上限");
    void ExpireFrequency()=>Sql("UPDATE native_submission_frequency SET until_utc=1 WHERE uid=99");
    ExpireFrequency();
    Check(Recover(snapshot)==0&&Exists(70),"目录采集早于频率等待结束，即使账号门控过期也不放行");
    var aged=DateTimeOffset.UtcNow.AddDays(-2);
    Sql($"""
        UPDATE native_posts SET updated='{aged:O}' WHERE uid=99 AND season=72 AND ep=70;
        UPDATE native_frequency_refusals SET updated='{aged:O}',refused='{aged.AddSeconds(1):O}' WHERE uid=99 AND ep=70;
        """);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    var continuous=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow,true);
    var exact=db.NativePosts(user).Single(p=>p.Episode==70);
    var afterWait=DateTimeOffset.UtcNow.AddDays(2);
    continuous.HoldPendingSubmission(db,"72",exact);
    continuous.HoldPendingSubmission(db,"072",exact);
    continuous.HoldPendingSubmission(db,"72",db.NativePosts(user).Single(p=>p.Episode==14));
    continuous.HoldEpisode("72",70,DateTimeOffset.UtcNow.AddMinutes(10));
    db.StartSubmissionFrequencyHold(user,DateTimeOffset.UtcNow);
    Check(Recover(snapshot,user,continuous)==0&&Exists(70)&&!continuous.EpisodeReady("72",70,afterWait),
        "账号另有生效中的冷却时不释放旧稿或本轮待核保护");
    ExpireFrequency();
    Check(Recover(Duplicate(70,-4),user,continuous)==0&&Exists(70)&&!continuous.EpisodeReady("072",70,afterWait),
        "频率等待结束仍需完整独立核对，存在锁定同集时不放行");
    Sql("""
        CREATE TRIGGER fail_frequency BEFORE INSERT ON events WHEN NEW.kind='NATIVE_TRANSFER_RECOVERED'
        BEGIN SELECT RAISE(ABORT,'synthetic failure'); END;
        """);
    try{Recover(snapshot,user,continuous);throw new Exception("应触发模拟事务失败");}
    catch(SqliteException ex)when(ex.SqliteErrorCode==19){
        Check(Exists(70)&&!continuous.EpisodeReady("72",70,afterWait),"恢复事务失败时同时保留分 P 回执和内存保护");
    }
    Sql("DROP TRIGGER fail_frequency");
    Check(Recover(snapshot,user,continuous)==1&&!Exists(70)&&Recover(snapshot,user,continuous)==0&&
        !continuous.EpisodeReady("72",70,DateTimeOffset.UtcNow)&&continuous.EpisodeReady("72",70,afterWait)&&
        continuous.EpisodeReady("072",70,afterWait)&&!continuous.EpisodeReady("72",14,afterWait),
        "同一授权只释放已确认拒绝的分 P 回执，保留其他待核和独立冷却，凭证仅消费一次");
    continuous.HoldPendingSubmission(db,"072",exact);
    Check(continuous.EpisodeReady("072",70,afterWait),"较晚到达的原传输回调不会重新锁住已恢复的集");
    continuous.Cancel();
    db.Stop();

    var original=db.AdvancePost(db.AdvancePost(Claim(db,71),"提交待核"),"已受理",9101,"BV0000009101");
    snapshot=await active.Sync(null,default);
    db.ObserveReviews(user,snapshot,original);
    NativeReview OriginalReview()=>db.NativeReviews(user).Single(r=>r.Aid==original.Aid);
    db.SaveRevision(OriginalReview(),new CutResult("revision.mp4",new string('D',64),null!));
    var prior=OriginalReview();
    NativePost SubmitRevision(){
        var claim=new NativePost(user,72,71,original.Title,prior.Digest,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim,prior);
        return db.AdvancePost(claim,"提交待核");
    }
    var editing=SubmitRevision();
    db.RecordSubmissionFrequencyRefusal(editing,new IOException("投稿频率受限"),prior);
    Check(db.NativePosts(user).Contains(editing)&&db.PreviousForCleanup(user).Contains(original)&&
        !db.PostingHoldActive(user,DateTimeOffset.UtcNow),"修订稿结果未知时不恢复旧回执，也不释放新占位");
    try{
        db.RecordSubmissionFrequencyRefusal(editing,Frequency(),prior with{Reason="冲突"});
        throw new Exception("审核链变化不允许还原");
    }catch(InvalidDataException){
        Check(db.NativePosts(user).Contains(editing)&&db.PreviousForCleanup(user).Contains(original)&&
            OriginalReview()==prior&&db.PostingHoldActive(user,DateTimeOffset.UtcNow),"审核链冲突时原稿与修订占位、账号等待同时保留");
    }
    db.RecordSubmissionFrequencyRefusal(editing,Frequency(),prior);
    Check(db.NativePosts(user).Contains(original)&&!db.PreviousForCleanup(user).Contains(original)&&OriginalReview()==prior&&
        db.SubmissionFrequencyUntil(user,DateTimeOffset.UtcNow)>DateTimeOffset.UtcNow.AddHours(23)&&
        db.UploadQuotaUntil(user,DateTimeOffset.UtcNow)==null,"修订明确受频率限制，完整还原原稿凭据及成片，不消耗修订次数");
    ExpireFrequency();
    var resumed=SubmitRevision();
    Check(db.NativePosts(user).Contains(resumed)&&db.PreviousForCleanup(user).Contains(original),
        "冷却后修订稿可再次领取原成片并保留原回执");
    db.RecordSubmissionFrequencyRefusal(resumed,Frequency(),prior);
    ExpireFrequency();

    const string series="星港魔女。";
    static string Omitted(int ep)=>$"第{ep}话『星港魔女』【中文字幕】";
    db.UpsertLibraryShow("90313",series,series,[],"73");
    db.SaveBangumiCalendar([new(100,"星港","星港",3,2026),new(101,series,series,1,2026)]);
    db.BindBangumi("90313",101);
    foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission("90313",flag,true);
    foreach(int ep in new[]{2,8}){
        var claim=new NativePost(user,73,ep,Omitted(ep),(ep+200).ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim);
        db.AdvancePost(claim,"未提交，待复核");
    }
    var missing=snapshot with{Captured=DateTimeOffset.UtcNow,
        Videos=[new(1,"BV0000000001",Omitted(1),0,""),new(3,"BV0000000003",Omitted(3),0,"")],
        Seasons=[new(73,"全12集【星港魔女。】【简中字幕】周一更新",0,2,[1,3],true)]};
    Check(Recover(missing with{Videos=[missing.Videos[0],missing.Videos[1] with{State=-4}]})==0&&
        Recover(missing with{Videos=[missing.Videos[0],missing.Videos[1] with{Title="第3话『星港魔女第二季』【中文字幕】"}]})==0,
        "历史标题省略句号时，单条公开或其他季度不构成同一标题模板证明");
    db.UpsertLibraryShow("90314","海港","星港魔女",[],"74");
    Check(Recover(missing)==0,"省略句号后若与另一部番的本地名重合，不推定归属");
    db.UpsertLibraryShow("90314","海港","海港",[],"74");
    Check(Recover(missing)==0,"改名后的历史别名仍占有名称，不应误放行");
    Sql("UPDATE shows SET aliases='{}' WHERE id='90314'");
    Check(Recover(missing)==2&&db.NativePosts(user).All(p=>p.Collection!=73),
        "本番唯一且两集公开成员同模板时，识别仅省略句号的两条未提交占位");
    db.UpsertLibraryShow("dream","Dreamland","Dreamland",[],"85");
    db.SaveBangumiCalendar([new(100,"星港","星港",3,2026),new(101,series,series,1,2026),new(109,"Dreamland","梦境世界",6,2026)]);
    db.BindBangumi("dream",109);
    foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("dream",key,true);
    var pendingBilingual=new NativePost(user,85,5,"第5话『梦幻之境 Dreamland』【简中字幕】",500.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(pendingBilingual);
    var bilingual=db.AdvancePost(pendingBilingual,"未提交，待复核");
    var translated=new CreatorDirectory(DateTimeOffset.UtcNow,
        [new(12,"BV1234567812","【梦幻之境 Dreamland】第2话【简中字幕】",0,"开放浏览"),
         new(13,"BV1234567813","第3话『梦幻之境 Dreamland』【简中字幕】",0,"开放浏览")],
        [new(85,"梦幻之境 周天更新",0,2,[12,13],true)],1);
    Check(Recover(translated with{Videos=[translated.Videos[0],translated.Videos[1] with{State=-4}]})==0&&
        Recover(translated with{Videos=[..translated.Videos,new(15,"BV1234567815","【梦幻之境】第5话",0,"开放浏览")]})==0&&
        db.NativePosts(user).Contains(bilingual),"双语证据不足或同集游离稿，不释放");
    Check(Recover(translated)==1&&Recover(translated)==0&&!db.NativePosts(user).Contains(bilingual),
        "两条公开双语稿证实旧合集译名时，中断且未提交的第五话自动回队一次");
}finally{
    SqliteConnection.ClearAllPools();
    foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
    if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
}

sealed class DirectoryFixture:HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get)throw new Exception("回执核查不得发起写请求。");
        var season=new{id=72,mid=99,title="全12集【星港】【简中字幕】周三更新",epCount=1,state=0};
        var section=new{id=73,mid=99,seasonId=72,epCount=1,state=0};
        var episodes=new[]{new{aid=1}};
        object data=request.RequestUri!.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=99,uname="本地测试"},
            "/x/web/archives"=>new{page=new{count=1},arc_audits=new[]{new{Archive=new{
                aid=1,bvid="BV0000000001",mid=99,title="第1话『星港』【简中字幕】",state=0}}}},
            "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season}}},
            "/x2/creative/web/season"=>new{season,sections=new[]{new{section,episodes}}},
            _=>throw new Exception("意外请求")
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
    }
}
