using Xuji.Core;
static class DispatchTests {
 public static async Task Run(string folder,Action<bool,string> check){
    var database=Path.Combine(folder,"scheduler","test.db");
    using var s=new Store(database);
    var show=s.EnsureMediaFixture();
    s.SetPermission(show,"upload",true);
    var input=Path.Combine(folder,"dispatch-src");
    Directory.CreateDirectory(input);
    var source=Path.Combine(input,"test.bin");
    File.WriteAllText(source,"fixture");
    long Add(int n)=>s.EnqueueRender(show,source,source,Path.Combine(folder,"dispatch-dst",n+".mp4"),source,source);
    var id=Add(1);
    var now=DateTimeOffset.UtcNow;
    var stock=new DispatchSettings(WorkMode.Stock,PriorityMode.Gaps);
    var before=s.Events().Count;
    var preview=s.PreviewDispatch(stock);
    check(preview.Single().Reason=="模式不执行"&&s.Events().Count==before&&s.Dispatch().Mode==WorkMode.Auto&&s.RenderJobs().Single().State=="queued","04-22 preview has no queue or intent changes");
    s.SetDispatch(stock);
    using(var copy=new Store(database))check(copy.Dispatch()==stock&&copy.Control().Intent=="stopped","04-22 persisted stock mode does not start");
    s.StartDrill();
    check(s.ClaimRender()==null&&!await s.ProcessIntake(default),"stock forbids rendering and intake");
    bool blocked=false;try{s.SetDispatch(new(WorkMode.Auto,PriorityMode.Normal));}catch(InvalidOperationException){blocked=true;}
    check(blocked&&s.Dispatch()==stock,"running mode cannot widen side effects");
    s.Stop();
    s.SetDispatch(new(WorkMode.Render,PriorityMode.Normal));s.StartDrill();
    var claimed=s.ClaimRender()!;
    check(claimed.Id==id&&s.ClaimRender()==null,"render only claims exactly one job");
    s.FinishRender(claimed,null,"TEST");
    var platform=new MemoryPlatform();
    bool denied=false;
    try{await new OfflineSubmissionFlow(s,platform).Execute("mock",show,1,1,"v1",s.Control().Generation);}catch(InvalidOperationException){denied=true;}
    check(denied&&platform.SubmitCalls==0&&s.Submissions().Count==0,"render only blocks direct submission too");
    s.Stop();
    s.SetDispatch(new(WorkMode.Prepare,PriorityMode.Repairs));s.StartDrill();
    check(!s.Dispatch().Upload&&s.Dispatch().Receive&&s.Dispatch().Render,"prepare separates media from submission");
    s.Stop();
    s.SetDispatch(new(WorkMode.Auto,PriorityMode.Normal));s.StartDrill();
    var data=new[]{"流量受影响","补档","新增","缺口"};
    string order(PriorityMode m)=>string.Join(",",data.OrderBy(x=>DispatchSettings.Rank(m,x)));
    check(order(PriorityMode.Normal)=="新增,补档,缺口,流量受影响"&&order(PriorityMode.Repairs).StartsWith("补档,")&&order(PriorityMode.Gaps).StartsWith("缺口,"),"04-21 mutually exclusive stable priority categories");
    Add(2);Add(3);
    const string account="xuji-offline-media";
    var receipt=s.BeginOfflineSubmission(account,show,1,9,"hold",s.Control().Generation);
    s.RecordOfflineRefusal(receipt.Attempt,-702);
    check(s.ClaimRender()==null,"04-26 short hold blocks automatic rendering");
    var gate=s.QuotaFor(account)!;
    s.CheckQuota(account,gate.Due,()=>-702);
    gate=s.QuotaFor(account)!;
    s.CheckQuota(account,gate.Due,()=>-702);
    var longGate=s.QuotaFor(account)!;
    var tick=longGate.Due.AddMinutes(-25);
    var active=s.TryAcquireLease("offline-upload:"+account,"fixture",tick,TimeSpan.FromMinutes(1))!;
    check(s.ClaimRender(tick)==null,"upload lease blocks opportunistic render");
    s.ReleaseLease(active);
    check(s.ClaimRender(tick.AddMilliseconds(1))==null,"less than 25 minutes is insufficient");
    var window=s.ClaimRender(tick)!;
    check(window!=null,"exactly 25 minute window permits one claim");
    s.FinishRender(window!,null,"TEST");
    using(var copy=new Store(database))check(copy.ClaimRender(tick)==null,"20 minute render cooldown survives reopen");
    s.CheckQuota(account,longGate.Due,()=>0);
    check(s.ClaimRender()!=null,"normal scheduling resumes after quota clears");
    s.Stop();
    await ReviewGates(folder,check);
 }
 static async Task ReviewGates(string folder,Action<bool,string> check){
    using var s=new Store(Path.Combine(folder,"scheduler","review.db"));
    var now=DateTimeOffset.UtcNow;
    const string id="Gate1", account="xuji-offline-media";
    SiteDetail detail=new(id,"联测",2,"日本",2,"ok",[1,2,3,4],[],[],[],[]);
    s.RecordScan(new("feed","main",now,[1,2,3,4,5,6,7],[detail]),now);
    s.ConfirmDiscovery("feed",id,2,now);
    foreach(var flag in new[]{"tracking","download","upload"})s.SetPermission(id,flag,true);
    s.SetFullCompletion(id,true);
    s.StartDrill();
    var generation=s.Control().Generation;
    var platform=new MemoryPlatform{LoseNextResponse=true};
    var flow=new OfflineSubmissionFlow(s,platform);
    var pending=await flow.Execute(account,id,2,4,"lost",generation);
    check(pending.State=="unknown","recovery fixture has unknown receipt");
    long aid=10000;
    for(int ep=1;ep<=3;ep++){
        var previous="";
        for(int i=0;i<4;i++){
            var intent=s.BeginOfflineSubmission(account,id,2,ep,$"v{i}",generation);
            aid++;
            s.AcceptOfflineReceipt(intent.Attempt,aid,"BV"+aid.ToString("D10"),now);
            var row=s.Submissions().Single(x=>x.Attempt==intent.Attempt);
            s.RecordReview(new(row,-2,"标题不符","v"+i,true,true,previous));
            if(i==0)check(s.PreviewDispatch(s.Dispatch()).Any(x=>x.Episode==ep&&x.Kind=="补档"&&x.Stage=="审核复核"&&x.TaskId==0),"review preview is manual only");
            previous=intent.Attempt;
        }
        bool denied=false;
        try{s.BeginOfflineSubmission(account,id,2,ep,"unexpected",generation);}catch(InvalidOperationException){denied=true;}
        check(denied&&s.ReviewQueue().Count==0,"blocked episode cannot resubmit "+ep);
        if(ep==1){
            check(s.Discoveries(now).Single().Eligible==2&&s.DiscoveryQueue(now).Select(x=>x.Episode).Order().SequenceEqual([2,3]),"blocked and pending episodes excluded without hiding other gaps");
            check(s.PlanFull(id,4,[1,2,3,4],[],2).First().Action=="审核剔除","full completion cannot revive a blocked episode");
        }
    }
    check(!s.CanRunScope("upload",id)&&!s.CanRunScope("preparation",id)&&s.DiscoveryQueue(now).Count==0,"three episode exclusions halt all new activity");
    check(!s.BatchPermission([id],"tracking",true).Single().Success,"batch enable cannot bypass review restore");
    var recovered=await flow.Execute(account,id,2,4,"lost",generation);
    check(recovered.State=="accepted"&&platform.SubmitCalls==1,"excluded show permits receipt-only recovery, never resubmit");
    s.RestoreReview(id);
    check(!s.DiscoveryQueue(now).Any()&&!s.Shows().Single().Upload,"restore requires explicit permissions");
    s.Stop();
 }
}
