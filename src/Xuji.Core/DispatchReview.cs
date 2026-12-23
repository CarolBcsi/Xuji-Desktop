namespace Xuji.Core;

public sealed record ReviewCheck(long EventId,string Attempt,string Show,int Season,int Episode,
    bool Traffic,string Result,string At);

public sealed partial class Store {
    // A review is a read-only account operation. A positive lookup authorizes neither
    // a revision nor an upload. Persist the observed evidence, not a second submission.
    void InitReviewChecks()=>Exec("""
        CREATE TABLE IF NOT EXISTS dispatch_review_checks(
          event_id INTEGER PRIMARY KEY, attempt TEXT NOT NULL, show_id TEXT NOT NULL, season INTEGER NOT NULL,
          episode INTEGER NOT NULL, traffic INTEGER NOT NULL, result TEXT NOT NULL, at TEXT NOT NULL,
          UNIQUE(attempt,traffic));
        """);

    public List<ReviewCheck> ReviewChecks(){
        InitReviewChecks();
        using var c=Cmd("SELECT * FROM dispatch_review_checks ORDER BY at,event_id");
        using var r=c.ExecuteReader();
        var rows=new List<ReviewCheck>();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),
            r.GetBoolean(5),r.GetString(6),r.GetString(7)));
        return rows;
    }

    // A missing quota fixture is not an affirmative response. Preview never opens
    // the second database or creates an account there.
    bool HasReviewQuota(){
        if(QuotaFor(SampleAccount)!=null)return false;
        var path=db.DataSource+".simulated-platform.db";
        if(!File.Exists(path))return false;
        try{
            using var fixture=new Store(path);
            return fixture.FixtureQuota(SampleAccount)==0;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){return false;}
    }

    string? RepairHold(){
        if(Pauses().Any(x=>x.Paused)||IsTransferOnly())return "存在暂停";
        if(QuotaFor(SampleAccount)!=null)return "账号限额待核实";
        if(Submissions().Any(x=>x.Account==SampleAccount&&x.State!="accepted"))return "仍有未决提交";
        if(Deliveries().Any(x=>x.Attempt!=""&&x.State!="回读一致"))return "回执回读待核实";
        var receipts=ReviewReceipts();
        if(receipts.Count==0)return "缺少受理回执";
        var latest=ReviewHistory().Where(x=>!x.Archived).GroupBy(x=>x.Evidence.Receipt.Attempt)
            .ToDictionary(x=>x.Key,x=>x.Last().Evidence);
        if(receipts.Any(r=>!latest.TryGetValue(r.Attempt,out var item)||item.Receipt!=r))
            return "回执未逐条核实";
        foreach(var group in receipts.GroupBy(x=>(x.Show,x.Season,x.Episode))){
            var items=group.Select(x=>latest[x.Attempt]).ToList();
            if(items.Any(i=>i.State!=0&&!Rejected(i)))return "在审、锁定或状态未知";
            if(!items.Any(i=>i.State==0))return "存在待处理补档";
        }
        return null;
    }

    public string RepairStatus(){
        string? hold=null;
        ReadHome(()=>hold=RepairHold());
        return hold??"本机回执已逐集核清；运行时还须模拟额度确认";
    }

    void NormalizePriority(long generation){
        if(Dispatch() is not {Priority:PriorityMode.Repairs,Mode:WorkMode.Auto}||
           RepairHold()!=null||!HasReviewQuota())return;
        Atomic(()=>{
            if(Control()!=("simulation",generation)||Dispatch() is not {Priority:PriorityMode.Repairs,Mode:WorkMode.Auto}
                ||RepairHold()!=null||!HasReviewQuota())return false;
            Exec("UPDATE dispatch_settings SET priority=$0 WHERE id=1",(int)PriorityMode.Normal);
            Event("REPAIR_PRIORITY_CLEARED","本机全部受理回执均有审核记录，补档清零，已切回常规顺序");
            return true;
        });
    }

    bool HigherWorkPending(){
        if(RepairHold()!=null)return true;
        if(Deliveries().Any(x=>x.State!="回读一致")||RenderJobs().Any(x=>x.State is "queued" or "running" or "needs_review")
           ||Inbox().Any(x=>x.Status is "等待" or "复检")||Intakes().Any(x=>x.State is not ("ready" or "cancelled")))return true;
        return Discoveries(DateTimeOffset.UtcNow).Any(x=>x.Bound&&(x.Status!="可信"||x.Eligible>0));
    }

    sealed record ReviewPick(DispatchRow Plan, ReviewEvent Source);
    IEnumerable<ReviewPick> ScheduledReviews(DispatchSettings selection,bool preview){
        var queue=ReviewQueue();
        if(queue.Count==0)yield break;
        var history=ReviewHistory().Where(x=>!x.Archived).ToLookup(x=>x.Evidence.Receipt.Attempt);
        var receipts=ReviewReceipts();
        var checks=ReviewChecks();
        var held=QuotaFor(SampleAccount)!=null;
        var unresolved=Submissions().Any(x=>x.Account==SampleAccount&&x.State!="accepted");
        var higher=queue.Any(x=>x.Traffic)&&HigherWorkPending();
        var quota=!preview&&queue.Any(x=>x.Traffic)&&!higher&&HasReviewQuota();
        foreach(var item in queue){
            var (show,season,ep,traffic)=item;
            var group=receipts.Where(x=>(x.Show,x.Season,x.Episode)==(show,season,ep)).ToArray();
            var current=group.Select(x=>history[x.Attempt].LastOrDefault()).ToArray();
            var last=current.LastOrDefault(x=>x!=null&&(!traffic||ReviewPolicy.Traffic(x.Evidence)));
            if(last==null)continue;
            var r=last.Evidence.Receipt;
            var prior=checks.FirstOrDefault(x=>x.Attempt==r.Attempt&&x.Traffic==traffic);
            var count=checks.Count(x=>x.Traffic&&group.Any(y=>y.Attempt==x.Attempt));
            var reason=prior!=null?(prior.EventId==last.Id?prior.Result:"证据已更新，原尝试已复核，请人工核对"):
                !group.Contains(r)||current.Any(x=>x==null)?"同集回执待核":
                traffic&&count>=2?"流量复核已达两次":
                selection.Mode!=WorkMode.Auto?"仅正常自动模式复核":
                !CanRunScope("upload",show)||!CanRunScope("preparation",show)||IsTransferOnly()||MigrationExcluded(show)?"暂停或未授权":
                held?"账号限额待核实":
                unresolved?"先核对未决提交":
                traffic&&higher?"等待新增、补档及缺口清空":
                traffic&&!quota?"仍公开，待模拟额度核实":"可只读复核";
            yield return new(new("审核复核",prior?.EventId??0,show,season,ep,traffic?"流量受影响":"补档",reason),last);
        }
    }

    // Delivery and review share the account lane. Receipt recovery always comes first.
    (DispatchRow? Plan,ReviewEvent? Review) NextAccountWork(DispatchSettings selection){
        var reviews=ScheduledReviews(selection,false).Where(x=>x.Plan.Reason=="可只读复核").ToList();
        var work=DeliveryPlan(selection).Where(x=>x.Reason is "待模拟提交" or "待回读" or "限额后重试");
        var jobs=RevisionPlan(selection).Where(x=>x.Reason is "修订回读" or "已确认修订");
        var next=InOrder(work.Concat(jobs).Concat(reviews.Select(x=>x.Plan)),selection.Priority)
            .OrderBy(x=>x.Reason=="限额后重试").FirstOrDefault();
        return (next,reviews.FirstOrDefault(x=>x.Plan==next)?.Source);
    }

    async Task CheckReviewReceipt(DispatchRow plan,ReviewEvent source,long generation,IOfflinePlatform platform,CancellationToken token){
        var row=source.Evidence.Receipt;
        var lease=TryAcquireLease("offline-upload:"+SampleAccount,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,TimeSpan.FromMinutes(2));
        if(lease==null)return;
        try{
            if(Control()!=("simulation",generation))return;
            OfflineReceipt[] observed;
            try{observed=await platform.Find(SampleAccount,row.Attempt,token);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){observed=[];}
            catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or FormatException or TimeoutException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){observed=[];}
            using var stamp=Cmd("SELECT accepted_at FROM offline_submissions WHERE attempt=$0 AND state='accepted'",row.Attempt);
            var ok=observed is {Length:1}&&observed[0]!=null&&stamp.ExecuteScalar() as string==observed[0].Completed.ToUniversalTime().ToString("O")&&OfflineSubmissionFlow.IsExactReceipt(observed[0],SampleAccount,row.Attempt,SubmissionIntentAt(row.Attempt),DateTimeOffset.UtcNow)
                &&observed[0].Aid==row.Aid&&observed[0].Bvid==row.Bvid;
            Atomic(()=>{
                using var fence=Cmd("SELECT 1 FROM leases WHERE resource=$0 AND owner=$1 AND fence=$2 AND generation=$3 AND expires>$4",
                    lease.Resource,lease.Owner,lease.Fence,generation,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                if(token.IsCancellationRequested||fence.ExecuteScalar()==null||Control()!=("simulation",generation)||NextAccountWork(Dispatch())!=(plan,source))return false;
                var traffic=plan.Kind=="流量受影响";
                var result=!ok?"查无唯一匹配回执，人工核实":traffic?"仍公开，回执匹配，待人工复核":"回执匹配，待人工修订";
                Exec("INSERT INTO dispatch_review_checks VALUES($0,$1,$2,$3,$4,$5,$6,$7)",source.Id,row.Attempt,row.Show,row.Season,row.Episode,traffic,result,DateTimeOffset.UtcNow.ToString("O"));
                Event("REVIEW_DISPATCH",$"{plan.Kind} · {row.Show} S{row.Season}E{row.Episode} · {result}");
                return true;
            });
        }finally{ReleaseLease(lease);}
    }
}
