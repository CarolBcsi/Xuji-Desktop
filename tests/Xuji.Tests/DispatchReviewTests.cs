using Xuji.Core;
static class DispatchReviewTests {
    const string Account="xuji-offline-media",Show="Priority";
    sealed class OnLookup(IOfflinePlatform inner,Action change):IOfflinePlatform {
        public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken ct)=>throw new Exception("复核不得提交");
        public async Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken ct){
            var rows=await inner.Find(account,attempt,ct);change();return rows;
        }
    }
    public static async Task Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-21 调度 "+name);
        void Traffic(bool ok,string name)=>check(ok,"07-41 复核 "+name);
        var folder=Directory.CreateDirectory(Path.Combine(temp,"dispatch-review-"+Guid.NewGuid().ToString("N"))).FullName;
        var fixture=Path.Combine(folder,"source");
        Directory.CreateDirectory(fixture);
        var media=Path.Combine(fixture,"input.bin");File.WriteAllText(media,"sample");
        Store Open(string file,PriorityMode mode,bool gaps=false){
            var s=new Store(Path.Combine(folder,file+".db"));
            if(gaps){
                var now=DateTimeOffset.UtcNow;
                var site=new SiteDetail(Show,"排序验证",1,"日本",1,"ok",[1,2,3,4,5,6],[3],[],[],[]);
                s.RecordScan(new("desk","main",now,[1,2,3,4,5,6,7],[site]),now);
                s.ConfirmDiscovery("desk",Show,1,now);
            }else s.UpsertLibraryShow(Show,"排序验证","",[],"");
            foreach(var flag in new[]{"tracking","download","upload"})s.SetPermission(Show,flag,true);
            s.SetDispatch(new(WorkMode.Auto,mode));s.StartDrill();
            return s;
        }
        async Task<SubmissionRow> Receipt(Store s,MemoryPlatform p,int ep)=>
            await new OfflineSubmissionFlow(s,p).Execute(Account,Show,1,ep,Guid.NewGuid().ToString("N"),s.Control().Generation);
        static ReviewEvidence Public(SubmissionRow r)=>new(r,0,"正常公开","短版",true,true);
        static ReviewEvidence Affected(SubmissionRow r)=>Public(r) with{Reason="稿件流量受影响"};
        static ReviewEvidence Repair(SubmissionRow r)=>Public(r) with{State=-2,Reason="标题不符"};
        foreach(var mode in new[]{PriorityMode.Normal,PriorityMode.Repairs,PriorityMode.Gaps}){
            using var s=Open(mode.ToString(),mode,true);
            var p=new MemoryPlatform();
            var repair=await Receipt(s,p,4);var affected=await Receipt(s,p,5);
            s.RecordReview(Repair(repair));s.RecordReview(Affected(affected));s.SetSampleQuotaResponse(0);
            var bindings=new List<(long id,int ep)>();
            foreach(var ep in new[]{2,6,1}){
                var file=Path.Combine(folder,$"{mode}-{ep}.mp4");
                var id=s.EnqueueRender(Show,media,media,file,media,media);var job=s.ClaimRender()!;
                File.WriteAllText(file,"fixture "+ep);
                s.FinishRender(job,new(file,job.SourceHash,job.TailHash,MediaEngine.Hash(file),new(1,2,2,true,"fixture")),"");
                bindings.Add((id,ep));
            }
            foreach(var (id,ep) in bindings)s.BindDelivery(id,1,ep);
            int[] expected=mode switch{PriorityMode.Repairs=>[4,6,1,2],PriorityMode.Gaps=>[1,2,6,4],_=>[6,4,1,2]};
            var list=s.PreviewDispatch(s.Dispatch());
            Test(list.Select(x=>x.Episode).SequenceEqual(expected.Append(5))&&s.ReviewChecks().Count==0,mode+" 四类混排只读预览");
            foreach(var ep in expected){
                var n=p.SubmitCalls;await s.ProcessDelivery(p,default);
                Test(ep==4?s.ReviewChecks().Single() is {Traffic:false,Episode:4}&&p.SubmitCalls==n:
                    s.Deliveries().Single(x=>x.Episode==ep).State=="回读一致"&&p.SubmitCalls==n+1,mode+" 领取第 "+ep+" 集");
            }
            await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Count==1&&s.ReviewChecks().Single().Result.Contains("待人工修订"),mode+" 未解决的补档继续阻止低优先级");
            foreach(var row in s.Submissions().Where(x=>x.Episode!=5))s.RecordReview(Public(row));
            await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Last() is {Traffic:true,Episode:5}&&p.SubmitCalls==5,mode+" 清空后查流量，不重投");
            await s.ProcessDelivery(p,default);
            Test(s.Dispatch().Priority==(mode==PriorityMode.Gaps?mode:PriorityMode.Normal)&&
                s.Events().Count(x=>x.Kind=="REPAIR_PRIORITY_CLEARED")== (mode==PriorityMode.Repairs?1:0),mode+" 仅补档模式自动回常规一次");
        }
        using(var s=Open("hold",PriorityMode.Repairs)){
            var p=new MemoryPlatform();
            async Task Stays(string reason){
                await s.ProcessDelivery(p,default);
                Test(s.Dispatch().Priority==PriorityMode.Repairs&&s.ReviewChecks().Count==0,reason+" 不得清零");
            }
            await Stays("空库");
            var r=await Receipt(s,p,1);
            await Stays("已受理无审核证据");
            s.RecordReview(Public(r) with{State=null,Terminal=false,Reason="在审"});
            s.SetSampleQuotaResponse(0);
            await Stays("状态未知");
            s.RecordReview(Repair(r) with{SourceReady=false});
            await Stays("缺源未修订");
            s.RecordReview(Public(r));
            s.SetScopePaused("upload","",true);await Stays("全局暂停");
            s.SetScopePaused("upload","",false);s.SetScopePaused("show",Show,true);await Stays("单番暂停");
            s.SetScopePaused("show",Show,false);s.SetTransferOnly(true);await Stays("仅传输");
            s.SetTransferOnly(false);s.SetSampleQuotaResponse(-702);await Stays("模拟额度受限");
            s.SetSampleQuotaResponse(0);
            var intent=s.BeginOfflineSubmission(Account,Show,1,2,"hold",s.Control().Generation);
            await Stays("存在未决意图");
            s.RecordOfflineRefusal(intent.Attempt,137022);
            await Stays("限额退避");
        }
        using(var s=Open("traffic",PriorityMode.Normal)){
            var p=new MemoryPlatform();
            var r=await Receipt(s,p,1);
            s.RecordReview(Affected(r));
            await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Count==0,"额度未知不复核");
            s.SetSampleQuotaResponse(0);
            var owner=s.TryAcquireLease("offline-upload:"+Account,"busy",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(1))!;
            await s.ProcessDelivery(p,default);Traffic(s.ReviewChecks().Count==0,"账号占用不领取");s.ReleaseLease(owner);
            await s.ProcessDelivery(new OnLookup(p,s.Stop),default);
            Traffic(s.ReviewChecks().Count==0,"查询中停机丢弃迟到结果");
            s.StartDrill();
            await s.ProcessDelivery(p,default);await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Single().Result.Contains("回执匹配")&&p.SubmitCalls==1,"同一受理只查一次，不另提交");
            var second=await Receipt(s,p,1);
            s.RecordReview(Affected(second) with{RevisionOf=r.Attempt});
            await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Count==2&&!s.IsReviewBlocked(Show,1,1),"第二次独立计次，不记弃集");
            var third=await Receipt(s,p,1);
            s.RecordReview(Affected(third) with{RevisionOf=second.Attempt});
            await s.ProcessDelivery(p,default);
            Traffic(s.ReviewChecks().Count==2&&s.ReviewQueue().Count==0,"达到上限不再进入");
            using var other=new Store(Path.Combine(folder,"traffic.db"));
            Traffic(other.ReviewChecks().Count==2&&other.ReviewBlocks().Count==0,"重新打开保留计数");
        }
        using(var s=Open("missing",PriorityMode.Normal)){
            var p=new MemoryPlatform();s.RecordReview(Repair(await Receipt(s,p,1)));
            await s.ProcessDelivery(new MemoryPlatform(),default);
            Test(s.ReviewChecks().Single().Result.Contains("人工核实")&&s.Submissions().Count==1,"独立平台查无回执不视为成功");
        }
    }
}