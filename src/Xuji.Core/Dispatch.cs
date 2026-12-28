namespace Xuji.Core;
public enum WorkMode { Auto,Stock,Prepare,Render }
public enum PriorityMode { Normal,Repairs,Gaps }
public sealed record DispatchSettings(WorkMode Mode,PriorityMode Priority){
    public bool Receive=>Mode is WorkMode.Auto or WorkMode.Prepare;
    public bool Render=>Mode is WorkMode.Auto or WorkMode.Prepare or WorkMode.Render;
    public bool Upload=>Mode is WorkMode.Auto or WorkMode.Stock;
    public string Label=>Mode switch{WorkMode.Auto=>"正常自动",WorkMode.Stock=>"仅投库存",WorkMode.Prepare=>"仅准备",WorkMode.Render=>"仅渲染",_=>"异常"};
    public string PriorityLabel=>Priority switch{PriorityMode.Normal=>"常规顺序",PriorityMode.Repairs=>"优先补档",PriorityMode.Gaps=>"优先缺集",_=>"异常"};
    public string Effects=>$"接收：{(Receive?"开":"关")} · 渲染：{(Render?"开":"关")} · 模拟投稿：{(Upload?"开":"关")} · 已有回执核对保留";
    public static int Rank(PriorityMode mode,string kind)=>(mode,kind) switch{
        (PriorityMode.Gaps,"缺口") or (PriorityMode.Repairs,"补档")=>0,
        (_,"新增")=>1,(_,"补档")=>2,(_,"缺口")=>3,(_,"流量受影响")=>4,_=>5
    };
}
public sealed record DispatchRow(string Stage,long TaskId,string Show,int Season,int Episode,string Kind,string Reason);
public sealed partial class Store {
    void InitDispatch()=>Exec("""
      CREATE TABLE IF NOT EXISTS dispatch_settings(id INTEGER PRIMARY KEY CHECK(id=1),mode INTEGER NOT NULL,priority INTEGER NOT NULL);
      CREATE TABLE IF NOT EXISTS quota_render_clock(id INTEGER PRIMARY KEY CHECK(id=1),last_start INTEGER NOT NULL);
      """);
    public DispatchSettings Dispatch(){
        InitDispatch();using var c=Cmd("SELECT mode,priority FROM dispatch_settings WHERE id=1");
        using var r=c.ExecuteReader();
        var selection=r.Read()?new DispatchSettings((WorkMode)r.GetInt32(0),(PriorityMode)r.GetInt32(1)):new(WorkMode.Auto,PriorityMode.Normal);
        if(!Enum.IsDefined(selection.Mode)||!Enum.IsDefined(selection.Priority))throw new InvalidDataException("调度模式异常，禁止执行");
        return selection;
    }
    public void SetDispatch(DispatchSettings selection){
        if(!Enum.IsDefined(selection.Mode)||!Enum.IsDefined(selection.Priority))throw new ArgumentException("未知调度选项");
        InitDispatch();Atomic(()=>WriteDispatch(selection));
    }
    bool WriteDispatch(DispatchSettings selection){
        if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再更换模式");
        if(Dispatch()==selection)return false;
        Exec("INSERT OR REPLACE INTO dispatch_settings VALUES(1,$0,$1)",(int)selection.Mode,(int)selection.Priority);
        Exec("UPDATE control SET generation=generation+1 WHERE id=1");
        Event("DISPATCH_SETTING",selection.Label+" · "+selection.PriorityLabel);return true;
    }
    // Stable identity is the tie breaker, not arrival order from concurrent readers.
    Dictionary<(string,int,int),string> WorkKinds(){
        InitDiscovery();
        return ReadGaps().Where(g=>g.Kind is "新增" or "缺口")
            .GroupBy(g=>(g.Id,g.Season,g.Episode))
            .ToDictionary(g=>g.Key,g=>g.Select(x=>x.Kind).Distinct().Count()==1?g.First().Kind:"待核实");
    }
    static IOrderedEnumerable<DispatchRow> InOrder(IEnumerable<DispatchRow> rows,PriorityMode mode)=>
        rows.OrderBy(x=>x.Stage switch{"回读" or "修订回读"=>0,"模拟投稿" or "审核复核" or "模拟修订"=>1,"渲染"=>2,_=>3})
        .ThenBy(x=>DispatchSettings.Rank(mode,x.Kind)).ThenBy(x=>x.Show,StringComparer.Ordinal)
        .ThenBy(x=>x.Season).ThenBy(x=>x.Episode).ThenBy(x=>x.TaskId);

    string? RenderBlock(DispatchSettings selection,DateTimeOffset now){
        if(!selection.Render)return "模式不执行";
        if(RenderJobs().Any(x=>x.State=="running"))return "已有渲染占用";
        if(selection.Mode!=WorkMode.Auto)return null;
        var hold=QuotaFor(SampleAccount);
        if(hold==null){
            if(Deliveries().Any(x=>x.State is "待模拟提交" or "限额后重试"))return "先处理可投稿库存";
            return null;
        }
        if(hold.Due-now<TimeSpan.FromMinutes(25))return "退避剩余不足25分钟，等待额度复核";
        InitLeases();
        using var occupied=Cmd("SELECT 1 FROM leases WHERE resource IN ($0,$1) AND generation=$2 AND expires>$3 LIMIT 1",
            "offline-upload:"+SampleAccount,"transfer:"+SampleAccount,Control().Generation,now.ToUnixTimeMilliseconds());
        if(occupied.ExecuteScalar()!=null)return "投稿或传输占用";
        using var c=Cmd("SELECT last_start FROM quota_render_clock WHERE id=1");
        if(c.ExecuteScalar() is long ms&&now-DateTimeOffset.FromUnixTimeMilliseconds(ms)<TimeSpan.FromMinutes(20))return "退避期渲染启动冷却20分钟";
        return null;
    }
    IEnumerable<DispatchRow> RenderPlan(DispatchSettings selection,DateTimeOffset now){
        var control=Control();
        var jobs=RenderJobs().Where(x=>x.State=="queued"||
            control.Intent=="simulation"&&x.Generation<control.Generation&&
            x is {State:"needs_review",Evidence:"",Error:"CANCELLED_OR_STOPPED" or "WORKER_INTERRUPTED"}).ToArray();
        if(jobs.Length==0)yield break;
        var block=RenderBlock(selection,now);
        var links=Intakes().Where(x=>x.RenderId>0).ToDictionary(x=>x.RenderId);
        var kinds=WorkKinds();
        foreach(var job in jobs){
            var link=links.GetValueOrDefault(job.Id);
            // Only resume a managed intake on a later run. The worker still
            // pins and hashes both inputs before starting the encoder.
            if(job.State!="queued"&&(link is not {State:"ready",Bind:false}||
               link.Show!=job.Show||link.Local!=job.Source||link.Output!=job.Output||link.Tail!=job.Tail||
               link.Digest!=job.SourceHash||link.TailHash!=job.TailHash||
               links.Values.Any(other=>other.Id!=link.Id&&other.Show==link.Show&&other.Season==link.Season&&other.Episode==link.Episode)||
               !File.Exists(job.Source)||!File.Exists(job.Tail)||Path.Exists(job.Output)))continue;
            var batch=ShortBatchItem(job.Id);
            var season=link?.Season??batch?.Season??0;var ep=link?.Episode??batch?.Episode??0;
            var reason=block??RenderProtection(job)??(!CanRunScope("preparation",job.Show)?"暂停或停止":!AllowIntakeRender(job.Id,job.Show)?"准备权限或缺集证据待核":"可领取");
            yield return new("渲染",job.Id,job.Show,season,ep,kinds.GetValueOrDefault((job.Show,season,ep),"本机样片"),reason);
        }
    }
    IEnumerable<DispatchRow> IntakePlan(DispatchSettings selection,DateTimeOffset now){
        var kinds=WorkKinds();
        foreach(var job in Intakes().Where(x=>x.State is "queued" or "retry" or "review")){
            var reason=!selection.Receive?"模式不执行":job.State=="review"?"待人工核实":job.Due>now?"等待重试":
                ArrivalHold(job)??(!IntakeCurrent(job)?"暂停、未授权或证据待核":"可领取");
            yield return new("接收",job.Id,job.Show,job.Season,job.Episode,kinds.GetValueOrDefault((job.Show,job.Season,job.Episode),"待核实"),reason);
        }
    }
    bool MirrorPaused(MirrorJob job,List<PauseScope> scopes,List<FeedPause> feeds){
        var r=job.Offer.Route;
        if(scopes.Any(p=>p.Paused&&(p.Scope=="preparation"||p.Scope=="show"&&p.Key==r.Show||p.Scope=="upload"&&job.Bind)))return true;
        if(feeds.Count==0)return false;
        var entry=FeedObservations().FirstOrDefault(x=>x.Source==r.Source&&x.Show==r.Show&&x.Season==r.Season&&x.Episode==r.Episode);
        return feeds.Any(p=>p.Source==r.Source||entry!=null&&Uri.TryCreate(entry.Mp4,UriKind.Absolute,out var url)&&
            p.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase));
    }
    IEnumerable<DispatchRow> MirrorPlan(DispatchSettings selection,DateTimeOffset now){
        var active=ReadMirrors(null,true);
        if(active.Length==0)yield break;
        var scopes=Pauses();var feeds=FeedPauses();
        foreach(var job in active){
            var gap=job.Offer.Gap;
            var reason=!selection.Receive||job.Bind&&!selection.Upload?"模式不执行":
                MirrorPaused(job,scopes,feeds)?"暂停中":job.State=="传输中"?"传输中":job.Retry>now?"等待重试":"可领取";
            yield return new("附件镜像",job.Id,gap.Id,gap.Season,gap.Episode,gap.Kind,reason);
        }
    }
    IEnumerable<DispatchRow> DeliveryPlan(DispatchSettings selection){
        var kinds=WorkKinds();
        foreach(var d in Deliveries().Where(x=>x.State!="回读一致")){
            var stage=d.State=="待回读"?"回读":"模拟投稿";
            var reason=!selection.Upload&&stage!="回读"?"模式不执行":d.State;
            yield return new(stage,d.RenderId,d.Show,d.Season,d.Episode,kinds.GetValueOrDefault((d.Show,d.Season,d.Episode),"本机样片"),reason);
        }
    }
    public void ReadHome(Action read){
        Exec("SAVEPOINT home_preview");
        try{read();}
        finally{Exec("ROLLBACK TO home_preview; RELEASE home_preview");}
    }
    public List<DispatchRow> PreviewDispatch(DispatchSettings selection){
        // Lazy schema initialization by older readers is rolled back as well.
        Exec("SAVEPOINT dispatch_preview");
        try{
            var now=DateTimeOffset.UtcNow;
            var reviews=ScheduledReviews(selection,true).Select(x=>x.Plan);
            return InOrder(DeliveryPlan(selection).Concat(RenderPlan(selection,now)).Concat(IntakePlan(selection,now)).Concat(MirrorPlan(selection,now)).Concat(RevisionPlan(selection)).Concat(reviews),selection.Priority).ToList();
        }finally{Exec("ROLLBACK TO dispatch_preview; RELEASE dispatch_preview");}
    }
    public RenderJob? ClaimRender(DateTimeOffset? at=null,long? expectedGeneration=null){
        InitRenderQueue();
        return Atomic<RenderJob?>(()=>{
            var control=Control();
            if(control.Intent!="simulation"||expectedGeneration!=null&&control.Generation!=expectedGeneration)return null;
            var selection=Dispatch();
            if(!selection.Render)return null;
            var now=at??DateTimeOffset.UtcNow;
            var next=InOrder(RenderPlan(selection,now).Where(x=>x.Reason=="可领取"),selection.Priority).FirstOrDefault();
            if(next==null)return null;
            var job=RenderJobs().Single(x=>x.Id==next.TaskId);
            var g=Control().Generation;
            Exec("UPDATE render_jobs SET state='running',generation=$0,error='' WHERE id=$1",g,job.Id);
            if(job.State=="needs_review")Event("RENDER_RESUMED",$"{job.Id} · {job.Error} · {job.Generation} → {g}");
            if(selection.Mode==WorkMode.Auto&&QuotaFor(SampleAccount)!=null)
                Exec("INSERT OR REPLACE INTO quota_render_clock VALUES(1,$0)",now.ToUnixTimeMilliseconds());
            var observed=selection.Mode==WorkMode.Prepare&&next.Kind=="本机样片"&&next.Episode>0?
                $"本机接收 S{next.Season} E{next.Episode}":next.Kind;
            Event("RENDER_CLAIMED",job.Id+" "+observed+" "+selection.PriorityLabel);
            return job with{State="running",Generation=g,Error=""};
        });
    }
}
