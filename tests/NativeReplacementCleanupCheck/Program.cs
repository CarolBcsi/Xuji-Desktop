using Xuji.Core;

const string Show="日历测试番季";
const long Uid=99;
if(args.Length!=0)throw new ArgumentException();
var name="XujiReplacementCleanup-"+Guid.NewGuid().ToString("N");
var temp=Directory.CreateDirectory(Path.Combine(@"E:\",name));
try{
    RuntimePaths.TestDirectory=temp.FullName;
    await Run();
}finally{
    RuntimePaths.TestDirectory=null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if(temp.Parent?.FullName==@"E:\"&&temp.Name==name&&!temp.Attributes.HasFlag(FileAttributes.ReparsePoint))
        temp.Delete(true);
}

static void Check(bool ok,string why){
    if(!ok)throw new InvalidOperationException(why);
    Console.WriteLine("PASS "+why);
}
static DirectoryVideo Video(long id,int ep)=>new(id,$"BV{id:D10}",$"第{ep}话【{Show}】【简中字幕】",0,"公开");
static CreatorDirectory Snapshot(DirectoryVideo[] videos,DirectorySeason[] seasons)=>new(DateTimeOffset.UtcNow,videos,seasons,1);
static CreatorDirectory Seed(Store db,int state=-4,bool link=true,bool published=true,bool sorted=true,string? reason=null,
    bool denied=false){
    db.UpsertLibraryShow("test",Show,Show,[],"71");
    db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
    db.BindBangumi("test",101);
    foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
    var first=Video(88,2);
    var next=Video(55,2);
    var old=new NativePost(Uid,71,2,first.Title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(old);
    db.AdvancePost(old,"已受理",first.Aid,first.Bvid);
    if(published)db.ObserveReviews(Uid,Snapshot([first],[]));
    var rejected=first with{State=state,Reason=reason??(state==-4?"已锁定":"审核退回")};
    db.ObserveReviews(Uid,Snapshot([rejected],[]));
    var prior=db.NativeReviews(Uid).Single();
    if(state==-4){
        // A lock may now prepare an edit. It never proves a platform denial.
        if(db.ReplacementOrigin(prior,db.Shows().Single(),101)?.EditUnavailable==true||
           NativeReview.SubmissionForbidden(prior.Reason)&&Store.AutomaticReview(prior,Snapshot([rejected],[])))
            throw new InvalidOperationException("锁定状态不得证明禁编辑，也不能放行有权利限制的稿件");
        prior=prior with{Action=published?NativeReview.Repair:NativeReview.First,Passed=published,Reason=rejected.Reason};
        typeof(Store).GetMethod("WriteReview",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!.Invoke(db,[prior]);
    }
    db.SaveRevision(prior,new("修订.mp4",new string('B',64),new MediaInfo(22,1920,1080,true,"yuv420p")){
        Source="原片.mp4",SourceWidth=1920,SourceHeight=1080},new string('C',64));
    prior=db.NativeReviews(Uid).Single();
    var repair=old with{Sha256=prior.Digest,Updated=DateTimeOffset.UtcNow};
    NativeAutoSlot? grant=null;
    if(denied){
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true,true);
        grant.ConfirmEditUnavailable(new CreatorQueueItem(0,"71",Show,2,prior.Title,prior.Output,"done","pending",
            false,false,false,false,null,true){Revision=prior});
    }
    var proof=link?db.ReplacementOrigin(prior,db.Shows().Single(),101,grant):null;
    if(denied)Check(proof is {EditUnavailable:true},"仅本次原稿确证不可编辑");
    db.ClaimPost(repair,prior);
    var post=db.AdvancePost(repair,"已受理",next.Aid,next.Bvid,prior,proof);
    if(sorted)db.AdvancePost(post,"已公开入集并核序");
    var group=new DirectorySeason(71,Show+" 周三更新",0,3,[1,next.Aid,3],true);
    var current=Snapshot([rejected,next,Video(1,1),Video(3,3)],[group]);
    db.ObserveReviews(Uid,current);
    if(grant!=null)Check(NativeReplacementCleanup.HasReplacement(db,db.NativePosts(Uid).Single(),grant),
        "定点入集后只唤醒确切替换稿的清理复核");
    return current;
}
static async Task Run(){
    using var db=new Store(RuntimePaths.Database);
    var current=Seed(db);
    NativeCleanupItem Plan(CreatorDirectory data)=>NativeReplacementCleanup.Preview(db,Uid,data).Single();
    var ready=Plan(current);
    if(!ready.Ready)throw new InvalidOperationException(ready.Blocked);
    Check(ready is {ShowId:"test",Subject:101,Season:1,Collection:71,Episode:2,Original.Aid:88,Replacement.Aid:55},
        "同一原稿、同番季集、补档稿公开且入集核序");
    Check(NativeReplacementCleanup.Preview(db,100,current).Length==0,"不使用别的账号的回执");
    var old=current.Videos[0];
    var next=current.Videos[1];
    var group=current.Seasons.Single();
    void Block(CreatorDirectory data,string why)=>Check(Plan(data) is {Ready:false,Blocked.Length:>0,Target:null},why);
    CreatorDirectory Replace(DirectoryVideo row)=>current with{Videos=current.Videos.Select(v=>v.Aid==row.Aid?row:v).ToArray()};
    CreatorDirectory Group(DirectorySeason set)=>current with{Seasons=[set]};
    Block(current with{Pages=2},"稿件缺页");
    Block(current with{Captured=current.Captured.AddHours(-2)},"目录过时");
    Block(current with{Captured=current.Captured.AddHours(1)},"目录时刻异常");
    Block(current with{Videos=current.Videos[1..]},"缺少旧稿不猜测");
    Check(NativeReplacementCleanup.Counts([Plan(current with{Videos=current.Videos[1..]})])==new NativeCleanupCounts(0,0,0,1,0),
        "完整目录已无两个原始编号，避免申请删除");
    Block(Replace(old with{State=0,Reason="公开"}),"两稿均公开，由人工选择");
    Block(Replace(old with{State=-30,Reason="审核中"}),"旧稿正在审核");
    Block(Replace(old with{Bvid=Video(32,2).Bvid}),"原稿 BVID 已变");
    Block(Replace(old with{Title=old.Title+" 周三更新"}),"原稿标题已变");
    Block(Replace(next with{Title=next.Title+" 周三更新"}),"补档标题已变");
    Block(Replace(next with{Bvid=old.Bvid}),"疑似重复身份");
    Block(Replace(next with{State=-30,Reason="审核中"}),"新稿正在审核");
    Block(Replace(next with{Reason="稿件流量受影响"}),"补档流量受限");
    Block(current with{Videos=[..current.Videos,Video(33,2)]},"第三个同集公开稿");
    Block(current with{Videos=[..current.Videos,Video(33,2) with{State=-30}]},"第三个同集在审稿");
    Block(current with{Videos=[..current.Videos,Video(33,2) with{Title=Show}]},"同番另有集号不明稿");
    Block(Group(group with{Complete=false}),"成员目录缺页");
    Block(Group(group with{Members=[1,3],Count=2}),"补档不在合集内");
    Block(Group(group with{Members=[1,88,55,3],Count=4}),"旧稿仍占合集位置");
    Block(Group(group with{Members=[55,1,3]}),"补档所在合集顺序已变");
    Block(Group(group with{Id=72}),"无恢复回执的同名新合集");
    Block(Group(group with{State=-1}),"合集状态异常");
    Block(current with{Seasons=[group,group with{Id=72,Count=0,Members=[]}]},"同名双合集");
    db.SetScopePaused("show","test",true);
    Block(current,"暂停名单");
    db.SetScopePaused("show","test",false);
    db.SetPermission("test","upload",false);
    Block(current,"已关闭投稿");
    db.SetPermission("test","upload",true);
    var originalPosts=db.NativePosts(Uid);
    var originalReviews=db.NativeReviews(Uid);
    var originalPrevious=db.PreviousForCleanup(Uid);
    int deletes=0,reads=0;
    Task<CreatorDirectory> Refresh(CancellationToken ct){
        reads++;
        var videos=deletes==0?current.Videos:current.Videos.Where(x=>x.Aid!=88).ToArray();
        return Task.FromResult(Snapshot(videos,current.Seasons));
    }
    Task Remove(ArchiveRemoval target,CancellationToken ct){
        Check(target.Uid==Uid&&target.Row is{Aid:88,State:-4}&&target.Matches(Uid,current),"仅将锁定原稿传给模拟移除回调");
        deletes++;return Task.CompletedTask;
    }
    await NativeReplacementCleanup.RunOneAsync(db,Uid,current,_=>Task.FromResult(current),Remove,()=>{},default);
    await NativeReplacementCleanup.RunOneAsync(db,Uid,current,_=>Task.FromResult(Replace(old with{State=0,Reason="公开"})
        with{Captured=DateTimeOffset.UtcNow}),Remove,()=>{},default);
    Check(deletes==0&&db.CleanupAttempts(Uid).Count==0,"缓存目录和回查发现原稿恢复公开时均不占位、不发送");
    var message=await NativeReplacementCleanup.RunOneAsync(db,Uid,current,Refresh,Remove,()=>{},default);
    Check(deletes==1&&reads==2&&message!=null&&db.CleanupAttempts(Uid)[88].Done,"删除前后均完整回查，只执行一次");
    Check(await NativeReplacementCleanup.RunOneAsync(db,Uid,current,Refresh,Remove,()=>{},default)==null&&deletes==1,
        "旧目录复用不重复请求");
    Check(originalPosts.SequenceEqual(db.NativePosts(Uid))&&originalReviews.SequenceEqual(db.NativeReviews(Uid))&&
        originalPrevious.SequenceEqual(db.PreviousForCleanup(Uid)),"不修改或删除原稿、审核和新稿回执");
    await RecoveryChecks();
    await DenialChecks();
    BindingChecks();
}

static string OtherFile()=>Path.Combine(Path.GetDirectoryName(RuntimePaths.Database)!,Guid.NewGuid().ToString("N")+".db");

static async Task DenialChecks(){
    foreach(int state in new[]{-2,-4}){
        var file=OtherFile();
        CreatorDirectory initial;
        using(var db=new Store(file)){
            initial=Seed(db,state,published:false,denied:true);
            var plan=NativeReplacementCleanup.Preview(db,Uid,initial).Single();
            if(!plan.Ready)throw new InvalidOperationException(plan.Blocked);
            Check(NativeReplacementCleanup.Counts([plan])==new NativeCleanupCounts(1,0,0,0,0),
                $"首次未公开，原稿明确禁编辑，{state} 正常补档可复核");
            var good=new NativeArchiveReadback(Uid,55,plan.Replacement.Bvid,plan.Replacement.Title,
                0,"开放浏览","",1,123,123,25,1,true,false){OwnerConfirmed=true,Auditing=false};
            var old=good with{Aid=88,Bvid=plan.Original.Bvid,State=state,Status=initial.Videos[0].Reason,Pending=true};
            Check(NativeReplacementCleanup.ConfirmReplacement(plan,good)&&NativeReplacementCleanup.ConfirmOriginal(plan,old),
                "新旧稿定点核对分别通过");
            foreach(var invalid in new[]{good with{Uid=100},good with{OwnerConfirmed=false},good with{Pending=true},
                good with{Explanation="稿件流量受到影响"},good with{Aid=88},good with{Parts=2}})
                Check(!NativeReplacementCleanup.ConfirmReplacement(plan,invalid),"不能凭目录省略新稿独立确认");
            foreach(var invalid in new[]{old with{Uid=100},old with{Auditing=true},old with{Explanation="版权限制"},
                old with{Aid=55},old with{Parts=2},old with{State=0}})
                Check(!NativeReplacementCleanup.ConfirmOriginal(plan,invalid),"不能忽略原稿变动或投诉");
            CreatorDirectory? fresh=null;
            Task<CreatorDirectory> Refresh(CancellationToken _){
                fresh=initial with{Captured=DateTimeOffset.UtcNow};
                return Task.FromResult(fresh);
            }
            int requests=0;
            Task Remove(ArchiveRemoval target,CancellationToken _){
                Check(target==plan.Target&&db.CleanupStillAllowed(plan,fresh!),"写入前复核原占位和完整身份");
                requests++;
                var refused=new InvalidDataException("模拟平台未允许删除");
                refused.Data["ArchiveRemovalDenied"]=state==-2?-404L:-403L;
                throw refused;
            }
            await NativeReplacementCleanup.RunOneAsync(db,Uid,initial,Refresh,Remove,()=>{},default,plan,(_,_)=>Task.FromResult(false));
            Check(requests==0&&db.CleanupAttempts(Uid).Count==0,"单稿未确认不占位、不删除");
            await NativeReplacementCleanup.RunOneAsync(db,Uid,initial,Refresh,Remove,()=>{},default,plan,(_,_)=>Task.FromResult(true));
            Check(requests==1&&db.CleanupAttempts(Uid)[88] is {Refused:true,Done:false}&&!db.CleanupStillAllowed(plan,fresh!),
                "平台拒绝保留回执，-404 同样不算删除成功");
        }
        using var reopened=new Store(file);
        var current=initial with{Captured=DateTimeOffset.UtcNow};
        Check(NativeReplacementCleanup.Counts(NativeReplacementCleanup.Preview(reopened,Uid,current))==new NativeCleanupCounts(0,0,1,0,0),
            "重启后可识别平台拒绝的单项和计数");
        Check(await NativeReplacementCleanup.RunOneAsync(reopened,Uid,current,_=>throw new InvalidOperationException(),
            (_,_)=>throw new InvalidOperationException(),()=>{},default)==null,"平台拒绝后不重复请求");
        var gone=current with{Captured=DateTimeOffset.UtcNow,Videos=current.Videos[1..]};
        Check(NativeReplacementCleanup.Preview(reopened,Uid,gone).Single().NeedsReadback,
            "独立目录证实原稿已无时才可走纯回读");
    }
}

static void BindingChecks(){
    foreach(var test in new[]{"退回","加长","旧版","未核序","权利限制","保留","人工移出","改绑","恢复成功","恢复他稿","恢复缺证","跨账号恢复"}){
        using var db=new Store(OtherFile());
        var current=Seed(db,test is "退回" or "加长"?-2:-4,test!="旧版",test!="加长",test!="未核序",
            test=="权利限制"?"已锁定 · 版权限制":null);
        NativeCleanupItem Plan()=>NativeReplacementCleanup.Preview(db,Uid,current).Single();
        if(test=="退回"){
            Check(Plan().Ready,"曾经公开，退回后正常补档已通过");
            continue;
        }
        if(test is "保留" or "人工移出"){
            var selected=test=="保留"?Video(111,2):Video(88,2);
            db.RecordSeasonRemoval(Uid,new(71,Show,2,1,selected.Aid,selected.Bvid,selected.Title,"","","",""),
                test=="保留"?88:111,1,2,false);
        }
        if(test=="改绑"){
            db.SaveBangumiCalendar([new(101,Show,Show,3,2026),new(102,Show,Show,3,2026)]);
            db.UnbindBangumi("test");
            db.BindBangumi("test",102);
        }
        if(test.Contains("恢复")){
            var replacement=Video(test=="恢复他稿"?66:55,2);
            var plan=new MissingSeasonPlan("test",101,Show,71,0,[new(replacement.Aid,replacement.Bvid,replacement.Title,2)],"",[]);
            var pending=new ReturnState(plan,72,"","",0,false,false);
            long user=test=="跨账号恢复"?100:Uid;
            db.SaveReturn(user,null,pending,true);
            current=current with{Seasons=[current.Seasons.Single() with{Id=72,Title=Show+" 周五更新"}]};
            Check(!Plan().Ready,"恢复未结束不允许清理");
            db.SaveReturn(user,pending,pending with{Done=true,Confirmed=test=="恢复缺证"?null:[replacement.Aid]});
            if(test=="恢复成功"){
                Check(Plan() is {Ready:true,Collection:72},"同账号已恢复新合集，准确回读对应的补档成员");
                current=current with{Seasons=[..current.Seasons,new(71,"另一部番",0,0,[],true)]};
                Check(!Plan().Ready,"原合集重新出现，停止沿用旧映射");
                continue;
            }
        }
        Check(Plan() is {Ready:false,Blocked.Length:>0},"阻断 "+test);
    }
}

static async Task RecoveryChecks(){
    foreach(var test in new[]{"拒绝","超时","未消失","回查缺页","回查乱序","取消","无授权","并发占位"}){
        string file=OtherFile();
        CreatorDirectory current;
        int deletes=0,reads=0;
        using var cts=new CancellationTokenSource();
        using(var db=new Store(file)){
            current=Seed(db);
            Task<CreatorDirectory> Read(CancellationToken ct){
                reads++;
                var snapshot=current with{Captured=DateTimeOffset.UtcNow};
                if(reads==1){
                    if(test=="并发占位"){
                        using var other=new Store(file);
                        var item=NativeReplacementCleanup.Preview(other,Uid,snapshot).Single();
                        Check(other.ReserveCleanup(item,snapshot),"另一执行者抢先占位");
                    }
                    return Task.FromResult(snapshot);
                }
                if(test!="未消失")snapshot=snapshot with{Videos=current.Videos[1..]};
                if(test=="回查缺页")snapshot=snapshot with{Pages=2};
                if(test=="回查乱序")snapshot=snapshot with{Seasons=[current.Seasons.Single() with{Members=[55,1,3]}]};
                return Task.FromResult(snapshot);
            }
            Task Remove(ArchiveRemoval removal,CancellationToken ct){
                deletes++;
                if(test=="拒绝")throw new UnauthorizedAccessException();
                if(test=="超时")throw new TimeoutException();
                if(test=="取消")cts.Cancel();
                return Task.CompletedTask;
            }
            void Guard(){if(test=="无授权")throw new UnauthorizedAccessException();}
            try{await NativeReplacementCleanup.RunOneAsync(db,Uid,current,Read,Remove,Guard,cts.Token);}
            catch(UnauthorizedAccessException)when(test is "拒绝" or "无授权"){}
            catch(TimeoutException)when(test=="超时"){}
            catch(OperationCanceledException)when(test=="取消"){}
            if(test=="无授权"){
                Check(deletes==0&&reads==0&&db.CleanupAttempts(Uid).Count==0,"无授权不回查、不占位、不发送");
                continue;
            }
            Check(deletes==(test=="并发占位"?0:1)&&!db.CleanupAttempts(Uid)[88].Done,"保留待核占位 "+test);
        }
        using var reopened=new Store(file);
        async Task<string?> Resume(CreatorDirectory data)=>await NativeReplacementCleanup.RunOneAsync(reopened,Uid,data,
            _=>throw new InvalidOperationException("不可自动重读"),(_,_)=>throw new InvalidOperationException("不可重发"),()=>{},default);
        Check(await Resume(current with{Captured=DateTimeOffset.UtcNow})==null&&!reopened.CleanupAttempts(Uid)[88].Done,
            "重开库原稿仍在时不重发 "+test);
        var gone=current with{Captured=DateTimeOffset.UtcNow,Videos=current.Videos[1..]};
        Check(await Resume(gone)!=null&&reopened.CleanupAttempts(Uid)[88].Done&&
            NativeReplacementCleanup.Preview(reopened,Uid,gone).Length==0,"仅凭完整新回查核销，不再调用移除 "+test);
    }
}
