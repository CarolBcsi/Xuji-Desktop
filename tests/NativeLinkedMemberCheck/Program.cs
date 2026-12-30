using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using static Fixture;

int passed=0;
void Test(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine($"PASS {++passed} {label}");
}
var root=Directory.CreateTempSubdirectory("Xuji-LinkedMember-").FullName;
void Change(string sql,string value){
    if(RuntimePaths.TestDirectory==null||!RuntimePaths.TestDirectory.StartsWith(root+Path.DirectorySeparatorChar))throw new Exception();
    using var connection=new SqliteConnection("Data Source="+RuntimePaths.Database);
    connection.Open();
    using var cmd=connection.CreateCommand();
    cmd.CommandText=sql;
    cmd.Parameters.AddWithValue("$value",value);
    if(cmd.ExecuteNonQuery()!=1)throw new Exception("测试时钟或模拟回执未更新");
}
void Time(long aid,int minutes)=>Change($"UPDATE native_posts SET updated=$value WHERE uid={Uid} AND aid={aid}",
    DateTimeOffset.UtcNow.AddMinutes(-minutes).ToString("O"));
void Review(NativeReview value)=>Change($"UPDATE native_reviews SET record=$value WHERE uid={Uid} AND aid={value.Aid}",
    JsonSerializer.Serialize(value));
NativeAutoSlot Seed(Store db){
    db.UpsertLibraryShow("harbor",Show,Show,[],Collection.ToString());
    db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
    db.BindBangumi("harbor",101);
    foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("harbor",key,true);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
    var initial=new NativePost(Uid,Collection,2,Name(Old),new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(initial);
    var accepted=db.AdvancePost(initial,"已受理",Old,Bv(Old));
    db.AdvancePost(accepted,"已公开入集并核序");
    Time(Old,80);
    db.ObserveReviews(Uid,new(DateTimeOffset.UtcNow,[Video(Old)],[],1));
    var prior=db.NativeReviews(Uid).Single();
    var edit=new NativeTrafficEdit(Uid,Old,Bv(Old),Collection,2,new string('B',64),8000,1400,1540,
        NativeTrafficEdit.Alternate,DateTimeOffset.UtcNow.AddMinutes(-70),DateTimeOffset.UtcNow.AddMinutes(-60),DateTimeOffset.UtcNow.AddMinutes(-20));
    Review(prior with{Edit=edit,Action=NativeReview.Second,Output="第二档.mp4",Digest=new string('C',64),
        Input=new("原片.mp4",1920,1080,new string('D',64))});
    prior=db.NativeReviews(Uid).Single();
    var origin=db.ReplacementOrigin(prior,db.Shows().Single(),101);
    Test(prior.CanSubmitLinked&&origin?.Kind==NativeTrafficEdit.Linked,"使用有明确账号、原稿和修订关系的受理回执");
    var next=initial with{Sha256=prior.Digest,Updated=DateTimeOffset.UtcNow};
    db.ClaimPost(next,prior,grant);
    db.AdvancePost(next,"已受理",New,Bv(New),prior,origin);
    return grant;
}
async Task Run(bool lose){
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,lose?"断线":"普通")).FullName;
    using var db=new Store(RuntimePaths.Database);
    var permit=Seed(db);
    var service=new Fixture{Lose=lose,TwoPages=true};
    using var creator=new NativeCreator(service,service);
    await creator.RestoreRemembered(new OfflineProfile(),default);
    NativePost Post()=>db.NativePosts(Uid).Single();
    async Task<CreatorDirectory> Refresh(bool includeGroup=true){
        CreatorDirectory data;
        if(creator.Directory is not {} before)data=await creator.Sync(null,default);
        else{
            var reads=service.ArchivePages.Count;
            var lists=service.SeasonLists;
            var focus=includeGroup?new HashSet<long>{Collection}:new HashSet<long>();
            var patch=await creator.PrefetchDirectoryAsync(before,Uid,focus,[db.PreviousForCleanup(Uid).Single(),Post()],null,default);
            if(!creator.AdoptPrefetch(patch,default))throw new Exception("定点回查失败 "+patch.Reason);
            data=creator.Directory!;
            Test(data.Captured==before.Captured&&reads==service.ArchivePages.Count&&lists==service.SeasonLists,
                "新旧稿与目标合集定点回查，不读账号列表，不更改完整目录时间");
        }
        db.ObserveReviews(Uid,data);
        return data;
    }
    Task<string> Reconcile()=>creator.Reconcile(RuntimePaths.Database,Post(),default,permit);
    async Task NoChange(string title,Type? expectedError=null){
        var writes=service.Writes;
        var current=Post();
        Type? actual=null;
        try{await Reconcile();}catch(Exception ex)when(ex.GetType()==expectedError){actual=ex.GetType();}
        Test(actual==expectedError&&service.Writes==writes&&Post()==current,title);
    }
    async Task Step(int number){
        service.ArchivePages.Clear();
        service.ArchiveDetails.Clear();
        service.SeasonLists=0;
        try{
            var message=await Reconcile();
            Console.WriteLine(message);
            Test(!lose&&service.Writes==number,$"第 {number} 步只执行一次");
        }catch(HttpRequestException e)when(lose&&e.HttpRequestError==HttpRequestError.ResponseEnded){
            Test(service.Writes==number,$"第 {number} 步服务端已执行但回执丢失");
        }
        Test(service.SeasonLists==0&&service.ArchiveDetails.SequenceEqual([Old,New])&&
            service.ArchivePages.SequenceEqual(number==2?[1,2]:[1]),
            number==2?"实际移出成员前才检查全部稿件页和这对稿件":"入集或排序只检查稿件首屏、新旧单稿和指定合集");
    }
    if(lose){
        service.HideNew=true;
        var priorDirectory=await Refresh();
        Test(priorDirectory.Videos.All(v=>v.Aid!=New),"初始目录尚未收录刚受理的新稿");
        service.HideNew=false;
        service.NewFirst=true;
    }
    var initial=await Refresh();
    var owner=db.Shows().Single();
    var names=new NativeAlias.Names(owner.Site,NativeAlias.For(db,owner.Season));
    var group=initial.Seasons.Single();
    NativeLinkedMember? Match(CreatorDirectory data)=>NativeLinkedMember.Match(db,Post(),data,owner,names);
    Test(Match(initial)!=null,"有明确锁定和退回状态的其他集仍可核实这对目标");
    if(!lose){
        CreatorDirectory Replace(DirectoryVideo row)=>initial with{Videos=initial.Videos.Select(v=>v.Aid==row.Aid?row:v).ToArray()};
        void Block(CreatorDirectory data,string label)=>Test(Match(data)==null,label);
        Block(Replace(Video(Old) with{Reason=Open}),"原稿恢复正常时阻断");
        Block(Replace(Video(Old) with{Reason=Limited+" · 版权争议"}),"限流理由变化时阻断");
        Block(Replace(Video(New) with{Reason=Limited}),"新稿也限流时阻断");
        Block(Replace(Video(New) with{State=-30}),"新稿仍审核时阻断");
        Block(Replace(Video(New) with{Title=Name(New)+"？"}),"新稿标题变化时阻断");
        Block(Replace(Video(Old) with{Bvid=Bv(981)}),"原稿编号变化时阻断");
        Block(initial with{Videos=[..initial.Videos,Video(330) with{Title=Name(Old)}]},"有第三份同集稿件时阻断");
        Block(initial with{Seasons=[group with{Members=[1,3,10],Count=3}]},"原稿未在合集且无移出凭据时阻断");
        Block(initial with{Seasons=[group with{Members=[1,Old,10,3]}]},"锁定成员原相对顺序不明时阻断");
        Block(Replace(Video(3) with{State=-30}),"其他集状态不明时阻断");
        Block(Replace(Video(10) with{Title=Name(3)}),"不干预其它重复集号");
        Block(initial with{Pages=initial.Pages-1},"目录缺页时阻断");
        var prior=db.NativeReviews(Uid).Single(x=>x.Aid==Old);
        Review(prior with{Digest=new string('E',64)});
        Block(initial,"修订成片校验值不对应时阻断");
        Review(prior);
        var review=db.NativeReviews(Uid).Single(x=>x.Aid==New);
        Review(review with{Replaces=review.Replaces! with{OriginalAid=3}});
        Block(initial,"关联编号变化时阻断");
        Review(review with{Replaces=review.Replaces! with{Kind=null}});
        Block(initial,"普通补档绝不进入限流替换");
        Review(review);
        var ordinary=await creator.Reconcile(RuntimePaths.Database,Post(),default);
        Test(ordinary.Contains("授权")&&service.Writes==0,"未授予本次连续流程权限时禁止替换");
        service.ChangeDetail=true;
        Test((await Reconcile()).Contains("新稿尚未确认开放浏览")&&service.Writes==0,"单稿回查时新稿状态已变化，不发加入请求");
        service.ChangeDetail=false;
        service.ChangeOriginalReason=true;
        Test((await Reconcile()).Contains("原稿限流说明")&&service.Writes==0&&Post().Stage=="已受理",
            "原稿单稿详情的限流理由变化，不能依据旧目录继续");
        service.ChangeOriginalReason=false;
        service.OpenOriginal=true;
        Test((await Reconcile()).Contains("原稿已恢复开放浏览")&&service.Writes==0&&Post().Stage=="已受理",
            "目录仍限流但原稿详情显示开放浏览，保留受理回执且不更改合集");
        service.OpenOriginal=false;
        service.AddedCopy=true;
        await NoChange("快照外新增同集稿件，停止入集并保留受理回执",typeof(ArchiveRefreshRequiredException));
        service.AddedCopy=false;
        var raw=JsonSerializer.SerializeToElement(new{section=SectionData(service.Members),episodes=Episodes(service.Members)});
        try{
            NativeCreator.ExistingSection(raw,Section,Uid,group,initial.Videos.ToDictionary(x=>x.Aid),service.Members,true);
            throw new Exception("原有人工操作不应被放宽");
        }catch(InvalidDataException){Test(true,"人工核序仍保留严格的默认成员检查");}
        Time(New,0);
        await NoChange("受理时间晚于原目录，未经核实不能入集");
        await Refresh(false);
        await NoChange("只核对稿件未核对合集，不能继续入集");
        await Refresh();
        Test(creator.Directory!.Videos.Single(v=>v.Aid==Old).Reason==Limited,
            "旧稿详情的状态和说明重复时，仍与原目录保持相同口径");
        Test(creator.VerifiedSince(creator.Directory!,New,Post().Updated,Collection)&&
            !creator.VerifiedSince(initial,New,Post().Updated,Collection),
            "只有本次已接纳的稿件与合集定点回查能证明当前回执");
    }
    await Step(1);
    Test(service.Members.SequenceEqual([1,Old,3,10,New])&&service.Removes==0,"新稿先入集，旧稿与原成员暂留");
    if(lose){
        Test(Post().Stage=="入集待核","加入响应丢失时已持久预留");
        await Refresh();
        await Reconcile();
        Test(service.Adds==1&&Post().Stage=="等待排序","回读已加入的新稿，不发第二次加入");
    }
    await Refresh();
    Test((await Reconcile()).Contains("五分钟")&&service.Writes==1,"新稿入集未满五分钟，保留原成员");
    Time(New,6);
    if(!lose){
        service.RenamedCopy=true;
        await NoChange("第二页同总数改名造成第三份同集稿，移出前仍须拦截",typeof(InvalidDataException));
        service.RenamedCopy=false;
    }
    await Step(2);
    Test(service.Members.SequenceEqual([1,3,10,New])&&service.Orders==0,
        "仅移出目标小节成员，保留原账号稿件以及其它锁定、退回成员");
    if(lose){
        var saved=service.Members;
        service.Members=[1,Old,3,10,New];
        await Refresh();
        Test((await Reconcile()).Contains("不重复")&&service.Removes==1,"移出响应丢失且目录滞后，不再发移出请求");
        service.Members=saved;
    }
    Time(New,6);
    await Refresh();
    if(!lose){
        service.MutateSectionAt=2;
        Test((await Reconcile()).Contains("成员编号")&&service.Orders==0&&Post().Stage=="等待排序",
            "核序写入前非目标成员编号变化会拦截排序");
    }
    await Step(3);
    if(lose){
        Test(Post().Stage=="排序待核","核序响应丢失时保留待核回执");
        await Refresh();
        await Reconcile();
    }
    Test(Post().Stage=="已公开入集并核序"&&service.Members.SequenceEqual([1,New,3,10])&&service.Writes==3,
        "按 1、2、3、10 数值顺序核实，所有非目标成员及其 ID 不变");
    Test(db.PreviousForCleanup(Uid).Single().Aid==Old&&creator.Directory!.Videos.Any(v=>v.Aid==Old),
        "原稿与历史回执都继续保留");
    await Reconcile();
    Test(service.Adds==1&&service.Removes==1&&service.Orders==1,"已完成后不重写");
}
async Task ReturnedSplit(string mode){
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"分P-"+mode)).FullName;
    using var db=new Store(RuntimePaths.Database);
    db.UpsertLibraryShow("harbor",Show,Show,[],Collection.ToString());
    db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
    db.BindBangumi("harbor",101);
    foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("harbor",key,true);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    var service=new Fixture{Split=true,HideNew=true};
    using var creator=new NativeCreator(service,service);
    await creator.RestoreRemembered(new OfflineProfile(),default);
    var initial=await creator.Sync(null,default);
    db.SetSeriesSplit(Uid,"harbor",101,Collection,initial,EpisodeSplit.DefaultSeries);
    var policy=db.SeriesSplitSettings(Uid).Single();
    db.StartDrill();
    var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
    EpisodePart[] Files(long aid)=>PartIds(aid).Select((cid,i)=>new EpisodePart(i+1,$"第 {i+1} 部分",
        Path.Combine(root,$"P{i+1:D3}.mp4"),(aid*10+i).ToString("X64"),120*i,120){UploadedCid=cid,EncodedSeconds=120}).ToArray();
    void Save(NativePost post,EpisodePart[] list)=>typeof(Store).GetMethod("WritePartManifest",
        System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
        .Invoke(db,[post,new[]{2},list,""]);
    var original=Files(Old);
    NativePost Claim(string sha)=>new(Uid,Collection,2,Name(Old),sha,0,"","传输中",DateTimeOffset.UtcNow);
    var temp=Claim(original[0].Sha256);
    db.ClaimPost(temp);
    var accepted=db.AdvancePost(temp,"已受理",Old,Bv(Old));
    db.AdvancePost(accepted,"已公开入集并核序");
    Time(Old,80);
    NativePost Post()=>db.NativePosts(Uid).Single();
    NativeReview Row()=>db.NativeReviews(Uid).Single(r=>r.Aid==Post().Aid);
    var old=Post();
    Save(old,original);
    var basis=new NativeSeriesRound(policy.Token,"harbor",101,1,Path.Combine(root,"原片.mp4"),new string('F',64),
        policy.Recipe,0,old.Sha256,JsonSerializer.Serialize(PartIds(Old)));
    Review(Row() with{SeriesRound=basis,Passed=true,Action=NativeReview.Public,Reason=Open});
    db.ObserveReviews(Uid,initial);
    var next=Files(New);
    var prior=Row() with{Output=next[0].File,Digest=next[0].Sha256,
        PartList=JsonSerializer.Serialize(next.Select(p=>p with{UploadedCid=0}))};
    Review(prior);
    var detail=await creator.ReadOwnArchiveAsync(old,default);
    Test(prior.RestartPublishedSplit&&prior.NextAttempt==0&&db.NoteCorrectableSplit(old,prior,initial,detail),
        "模拟分 P 曾通过再退回，已核本人和每段，开始无尾新稿 · "+mode+" · "+prior.Summary);
    var second=Claim(prior.Digest);
    var link=db.ReplacementOrigin(prior,db.Shows().Single(),101,grant);
    db.ClaimPost(second,prior,grant);
    Save(second,next);
    db.AdvancePost(second,"已受理",New,Bv(New),prior,link);
    service.HideNew=false;
    void Drop(){
        service.Members=service.Members.Where(a=>a!=Old).ToArray();
        service.Deleted=mode!="仅移出";
    }
    if(mode is "已删" or "仅移出")Drop();
    async Task Sync(){
        var batch=await creator.Sync(null,default);
        db.ObserveReviews(Uid,batch);
    }
    Task<string> Next()=>creator.Reconcile(RuntimePaths.Database,Post(),default,grant);
    await Sync();
    Test(Row() is {Action:NativeReview.Public,Passed:true,SeriesRound.Level:0}&&!NativeReplacementCleanup.IsCleanupOrigin(prior,link),
        "新稿已公开，旧稿不得进入自动删除");
    if(mode=="未删"){
        var current=Row();
        Review(current with{Replaces=null});
        await Next();
        Test(service.Writes==0,"没有明确新旧关系不改合集");
        Review(current);
        service.WrongOld=true;
        await Next();
        Test(service.Writes==0,"旧分 P 最后一段身份变化不能换入");
        service.WrongOld=false;
        service.WrongNew=true;
        await Next();
        Test(service.Writes==0,"新分 P 本人回执的末段变化不写入");
        service.WrongNew=false;
        service.WrongPage=true;
        await Next();
        Test(service.Writes==0,"新稿公开页只有头一段匹配不放行");
        service.WrongPage=false;
        service.WrongSectionCid=Old;
        try{await Next();}catch(InvalidDataException e)when(e.Message.Contains("分段")){}
        Test(service.Writes==0,"小节把旧稿指向另一段时不写入");
        service.WrongSectionCid=0;
    }
    var reason=await Next();
    Test(service.Adds==1&&service.Removes==0&&service.Members.Contains(New),
        $"先核实并添加整条分 P 新稿，未移除旧稿 · {mode} · {reason}");
    if(mode=="中途删")Drop();
    Time(New,7);
    await Sync();
    if(mode is "未删" or "丢回执"){
        if(mode=="未删"){
            service.WrongSectionCid=New;
            try{await Next();}catch(InvalidDataException e)when(e.Message.Contains("分段")){}
            Test(service.Writes==1&&service.Members.Contains(Old),"已加入的新成员指向另一段时绝不移出旧成员");
            service.WrongSectionCid=0;
        }
        if(mode=="丢回执")service.Lose=true;
        try{await Next();}catch(HttpRequestException)when(service.Lose){}
        Test(service.Removes==1&&service.Members.SequenceEqual([1,3,10,New]),"仅移出退回旧稿的合集成员 · "+mode);
        if(service.Lose){
            service.Lose=false;
            service.Members=[1,Old,3,10,New];
            await Sync();
            await Next();
            Test(service.Removes==1&&service.Writes==2,"移出响应丢失且目录滞后时不再请求");
            service.Members=[1,3,10,New];
        }
        await Sync();
    }
    for(int i=0;i<3&&Post().Stage!="已公开入集并核序";i++){reason=await Next();await Sync();}
    Test(Post().Stage=="已公开入集并核序"&&service.Members.SequenceEqual([1,New,3,10])&&service.Orders==1&&
        service.Adds==1&&service.Removes==(mode is "未删" or "丢回执"?1:0),"新稿按集号到位，无额外移除 · "+mode+" · "+reason);
    grant.Cancel();
}
await HistoricalMemberChecks.Run(root,Test);
foreach(var mode in new[]{"已删","仅移出","未删","中途删","丢回执"})await ReturnedSplit(mode);
await Run(false);
await Run(true);
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"人工保留")).FullName;
using(var db=new Store(RuntimePaths.Database)){
    var grant=Seed(db);
    var service=new Fixture();
    using var creator=new NativeCreator(service,service);
    await creator.RestoreRemembered(new OfflineProfile(),default);
    var data=await creator.Sync(null,default);
    db.ObserveReviews(Uid,data);
    db.RecordSeasonRemoval(Uid,new(Collection,Show,2,2,333,Bv(333),Name(Old),"","","",""),Old,Section,3333,false);
    await creator.Reconcile(RuntimePaths.Database,db.NativePosts(Uid).Single(),default,grant);
    Test(service.Writes==0,"旧稿是用户明确保留项时不替换");
}
Console.WriteLine($"离线验收 {passed} 项全部通过");
