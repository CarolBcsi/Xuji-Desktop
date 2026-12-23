#:project ../src/Xuji.Core/Xuji.Core.csproj
#:property PublishAot=false
#:property AssemblyName=Xuji.Tests
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("review-flow-").FullName;
var path=Path.Combine(root,"fixture.db");
var input=Path.Combine(root,"shows.json");
File.WriteAllText(input,"""{"items":[{"id":"review","site":"测试","local":"测试","seasonId":72,"enabled":true,"downloadEnabled":true,"uploadEnabled":true}]}""");
void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
const string signal="稿件流量受影响";
foreach(var s in new[]{"","开放浏览","解除限流","稿件流量受影响已解除","可能稿件流量受影响","不是稿件流量受影响","开放浏览 · 稿件流量受影响","稿件流量受影响？"})
    Check(!NativeReview.TrafficAffected(0,s),"排除 "+s);
Check(!NativeReview.TrafficAffected(-2,signal),"非公开状态");
var reported=signal+" · 稿件中发现问题。";
Check(NativeReview.TrafficAffected(0,reported),"真实平台描述与说明合并后识别");
Check(!NativeReview.TrafficAffected(0,signal+" · 已解除限制"),"解除限制不再计入");
var listed=NativeArchive.List([new(1,"BV0000000001","测试",0,reported)]).Videos.Single();
Check(listed.Status=="公开限流"&&listed.Matches("公开","")&&listed.Matches("公开限流",""),"公开和限流筛选均可找到");
var receipt=new NativePost(1,72,1,"第1话【测试】","source",0,"","传输中",DateTimeOffset.UtcNow);
var video=new DirectoryVideo(11,"BV1234567890",receipt.Title,0,signal);
CreatorDirectory Snapshot()=>new(DateTimeOffset.UtcNow,[video],[new(72,"测试",0,1,[11],true)],1);
NativeReview Sync(Store store){
    store.ObserveReviews(1,Snapshot());
    return store.NativeReviews(1).Single();
}
using(var db=new Store(path)){
    db.Import(input);
    db.ClaimPost(receipt);
    receipt=db.AdvancePost(db.AdvancePost(receipt,"提交待核"),"已受理",11,video.Bvid);
    var a=Sync(db);
    var selected=new HashSet<(long,int)>{(72,1)};
    Check(db.ReviewCandidates(1,selected).Single()==a,"本批范围内可取");
    Check(db.ReviewCandidates(1,new HashSet<(long,int)>()).Length==0&&
          db.ReviewCandidates(2,selected).Length==0&&
          db.ReviewCandidates(1,new HashSet<(long,int)>{(73,1),(72,2)}).Length==0,"空范围、跨账号、跨合集、跨集均排除");
    Check(db.ReviewSource(a)==null,"缺少原始接收记录不自动出片");
    Check(a.Passed&&a.Restricted&&a.Action==NativeReview.First&&!a.CanSubmitRevision&&a==Sync(db),"公开限流，重复同步不消耗次数");
    db.SaveRevision(a,new CutResult("draft1","one",null!));
    a=Sync(db);
    Check(db.ReviewCandidates(1,selected).Length==0,"已生成草稿不重复领取");
    Check(a.Output=="draft1","同步保留成片");
    db.NextRestrictedDraft(a,Snapshot());
}
using(var db=new Store(path)){
    var b=Sync(db);
    Check(b.Restricted&&b.Action==NativeReview.Second&&b.Attempt==0&&b.Tail=="新长审核.mp4","重启保留第二档");
    db.SaveRevision(b,new CutResult("draft2","two",null!));
    b=Sync(db);
    bool denied=false;
    try{db.ClaimPost(receipt with {Sha256="two",Stage="传输中",Aid=0,Bvid=""},b);}catch(InvalidDataException){denied=true;}
    Check(denied&&db.NativePosts(1).Single()==receipt&&db.NativeReviews(2).Length==0,"拒绝新投并保留原回执");
    Check(!Store.StopUpload([b,b,b])&&db.Shows().Single().Upload,"公开不计失败");
    var shows=db.Shows().ToArray();
    Check(NativeReceiptView.From(receipt,Snapshot()).Online.Contains("公开限流"),"回执显示状态");
    var aliases=NativeAlias.Index(db);
    Check(NativeRepairAudit.Build(Snapshot(),shows,aliases,1,[receipt]).Single().Action=="本地修订","关联原稿");
    Check(NativeRepairAudit.Build(Snapshot(),shows,aliases,2,[receipt]).Single().Action=="待核","账号不符仅待核");
    video=video with{Reason="稿件流量受影响已解除"};
    Check(Sync(db).Action==NativeReview.Public&&NativeRepairAudit.Build(Snapshot(),shows,aliases,1,[receipt]).Length==0,"解除清除修订标志");
    video=video with{State=-2,Reason="退回"};
    Check(Sync(db).Action==NativeReview.Repair,"通过后退回");
    var rejected=b with{Passed=false,Action=NativeReview.Stop,Attempt=2,Reason="退回"};
    var two=rejected with{Episode=2,Aid=12};
    var three=rejected with{Episode=3,Aid=13};
    Check(!Store.StopUpload([rejected,two,three with{Collection=73}])&&
          !Store.StopUpload([rejected,two,three with{Uid=9}]),"不同合集、不同账号不串联停投");
    Check(Store.StopUpload([rejected,two,three with{Action="待回查"},three with{Episode=4,Aid=14}]),"未终结稿件不干扰其他三集的累计结果");
    Check(Store.StopUpload([rejected,two,three])&&!Store.StopUpload([rejected,rejected,two]),"按不同集累计失败");
    Check(!rejected.CanEdit&&!rejected.CanSubmitRevision&&rejected.Observe(-2,"退回").Action==NativeReview.Stop,"末档停投不因重复轮询恢复");
    Check(rejected.Observe(0,"开放浏览").Observe(-2,"退回").Action==NativeReview.Repair,"后续通过后明确退回，重走短版");
    Check((rejected with{Attempt=0}).Observe(-4,"已锁定").Action=="锁定待核","无通过证据的锁定不跳短版");
}
