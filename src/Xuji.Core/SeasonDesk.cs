namespace Xuji.Core;

public sealed record DeskMetric(string Name,int Count,int Highest);
public sealed record DeskRow(int Episode,SourceRoute? Route,int Options,bool Listed,string Gap,
    string Wait,int Failures,DateTimeOffset? RetryAt,string Intake,string Render,string Submission,string Archive,
    string Membership,long IntakeId,long RenderId,bool Received,bool Completed,bool CanReceive,bool CanMirror,bool Review,string Next){
    public string Provider=>Route?.Provider??"—";
    public string Line=>Route?.Line is {Length:>0} line?line+" · "+Route.OriginalLabel:"—";
    public string Retry=>RetryAt?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"—";
    public string Receipt=>CanMirror?"投递 / 镜像":CanReceive?"投递":"—";
    public string Origin{get;init;}="—";
    public string Position{get;init;}="—";
    public bool Active{get;init;}
    public bool Subscribed{get;init;}=true;
    public string SubscriptionLabel=>Subscribed?"追踪":"仅观察";
}
public sealed record DeskReport(string Show,int Season,string Title,string Intent,long Generation,string Status,
    string Revision,DeskRow[] Rows,DeskMetric[] Metrics){
    internal bool Matches(DeskReport other)=>
        (other with{Rows=Rows,Metrics=Metrics})==this&&other.Rows!=null&&other.Metrics!=null&&
        Rows.SequenceEqual(other.Rows)&&Metrics.SequenceEqual(other.Metrics);
    public DeskRow[] Filter(string kind,int? episode=null)=>Rows.Where(r=>
        (episode==null||r.Episode==episode)&&(kind switch{
            "全部"=>true,"订阅范围"=>r.Subscribed,"未订阅"=>!r.Subscribed,"可投递"=>r.CanReceive,"可镜像"=>r.CanMirror,"处理中"=>r.Active,
            "待核对"=>r.Review,"本机副本"=>r.Received,"成片记录"=>r.Completed,
            "缺口"=>r.Gap=="缺口","新增"=>r.Gap=="新增",
            _=>throw new ArgumentException("未知筛选条件。")
        })).ToArray();
}

public sealed partial class Store {
    // Keep every layer (including clocks and any lazy schema creation) inside
    // one snapshot. A desk read never commits a task, approval or observation.
    public DeskReport ReadDesk(string show,int season){
        Exec("SAVEPOINT season_desk");
        try{return ProjectDesk(show,season,DateTimeOffset.UtcNow);}
        finally{
            if(SQLitePCL.raw.sqlite3_get_autocommit(db.Handle!)==0)
                Exec("ROLLBACK TO season_desk; RELEASE season_desk");
        }
    }

    DeskReport ProjectDesk(string show,int season,DateTimeOffset now){
        var item=ShelfShow(show,season);
        var control=Control();
        var mode=Dispatch();
        var rule=Subscription(show,season);
        var edition=CurrentEdition(show,season);
        var available=RawSourceOptions(show,season);
        var options=ApplyEdition(available,edition).ToLookup(x=>x.Episode);
        var mapped=available.Select(x=>x.Episode).ToHashSet();
        var catalog=Discoveries(now).SingleOrDefault(x=>x.Id==show&&x.Season==season&&x.Bound);
        var site=catalog?.Site;
        EpisodeWork? work=null;
        bool archiveHeld=false;
        if(catalog?.LastGood!=null){
            var target=new EpisodeTarget(catalog.Site,show,season);
            try{work=ReadEpisodeWork(target with{Account=ArrivalAccount(show,season)});}
            catch(InvalidOperationException){
                // No automatic choice between accounts and no unverified
                // absence. Retain inventory for inspection only.
                archiveHeld=true;
                work=ReadEpisodeWork(target);
            }
        }
        bool hasArchive=work?.Stamp.Batch!=null;
        var status=(work?.Status??"没有已核准的详情")+" · "+mode.Label+
            (archiveHeld?" · 档案不完整或归属冲突，暂停收件":hasArchive?" · 已合并本地档案":" · 未核实档案");
        if(rule.Mode!="全季")status+=" · 订阅："+(rule.Label.Length<=42?rule.Label:rule.Label[..40]+"…");
        var inventory=work?.Sheet.Rows.Where(x=>x.Source||x.Local||x.Rendered||x.Aid!=null||
            x.State is not ("未核实" or "清单未见")).ToDictionary(x=>x.Episode)??[];
        var candidates=work?.Candidates.ToHashSet()??[];
        var gaps=ReadGaps().Where(x=>x.Id==show&&x.Season==season&&x.Site==site).ToDictionary(x=>x.Episode);
        var waits=WaitSnapshot(now,new()).Rows.Where(x=>x.Site==site&&x.Show==show&&x.Season==season).ToDictionary(x=>x.Episode);
        var watching=Inbox().Where(x=>x.Gap.Id==show&&x.Gap.Season==season&&x.Status is "等待" or "复检")
            .ToDictionary(x=>x.Gap.Episode);
        var mirrors=MirrorJobs().Where(x=>x.Offer.Gap.Id==show&&x.Offer.Gap.Season==season)
            .GroupBy(x=>x.Offer.Gap.Episode).ToDictionary(g=>g.Key,g=>g.MaxBy(x=>x.Id)!);
        var all=Intakes();
        var origins=all.Where(x=>x.RenderId>0).ToLookup(x=>x.RenderId);
        var intakes=all.Where(x=>x.Show==show&&x.Season==season).ToDictionary(x=>x.Episode);
        var renders=RenderJobs().Where(x=>x.Show==show).ToDictionary(x=>x.Id);
        var deliveries=DeliveryProjection(true).Where(x=>x.Show==show&&x.Season==season).ToDictionary(x=>x.Episode);
        var submissions=Submissions().Where(x=>x.Show==show&&x.Season==season).ToLookup(x=>x.Episode);
        var legacy=MigrationHistory().Where(x=>x.State=="待核实"&&(x.ShowId==show||x.ShowId=="")).ToArray();
        var excluded=ReviewBlocks().Where(x=>x.Show==show&&(x.Season==season||x.Season==0))
            .Select(x=>x.Season==0?0:x.Episode).ToHashSet();
        var numbers=mapped.Concat(inventory.Keys).Concat(gaps.Keys).Concat(watching.Keys)
            .Concat(mirrors.Keys).Concat(intakes.Keys).Concat(deliveries.Keys).Concat(submissions.Select(g=>g.Key))
            .Distinct().Order().ToArray();
        bool preparing=CanRunScope("preparation",show)&&item.Tracking&&item.Download;
        bool uploading=CanRunScope("upload",show)&&item.Tracking&&item.Download&&item.Upload&&mode.Upload;
        bool enabled=!archiveHeld&&work?.Status=="可信"&&mode.Receive&&preparing;
        var rows=new List<DeskRow>();
        foreach(int n in numbers){
            var cell=inventory.GetValueOrDefault(n);
            var gap=gaps.GetValueOrDefault(n);
            var wait=waits.GetValueOrDefault(n);
            var watch=watching.GetValueOrDefault(n);
            var mirror=mirrors.GetValueOrDefault(n);
            var job=intakes.GetValueOrDefault(n);
            var delivery=deliveries.GetValueOrDefault(n);
            var subs=submissions[n];
            var route=options[n].FirstOrDefault() is {} first?first with{Alternatives=options[n].Count()-1}:null;
            var pending=mirror?.State is "等待" or "传输中" or "退避" or "待复核";
            var origin=job!=null?ReadRoute(job.Id,true):watch!=null?ReadRoute(watch.Id,false):mirror?.Offer.Route;
            bool wrongOrigin=origin!=null&&(origin.Show,origin.Season,origin.Episode)!=(show,season,n);
            bool blocked=excluded.Contains(0)||excluded.Contains(n);
            var held=blocked||job?.State=="review"||mirror?.State=="待复核"||subs.Any(x=>x.State is "unknown" or "intent");
            var received=job?.State=="ready"&&job.Site==site;
            long rid=job?.RenderId is >0?job.RenderId:delivery?.RenderId??0;
            var render=renders.GetValueOrDefault(rid);
            var mismatch=wrongOrigin||job!=null&&job.Site!=site||delivery!=null&&delivery.RenderId!=rid||
                rid>0&&(render==null||job!=null&&(!received||origins[rid].Count()!=1||
                    render.Ffmpeg!=job.Encoder||render.Source!=job.Local||render.Output!=job.Output||render.Tail!=job.Tail||
                    render.SourceHash!=job.Digest||render.TailHash!=job.TailHash));
            string? outputHash=null;
            if(render?.State=="completed"&&!mismatch){
                try{CheckDeskCompletion(render);outputHash=EvidenceRecord(render).OutputHash;}
                catch(InvalidOperationException){mismatch=true;}
            }
            if(delivery!=null&&delivery.Hash!=outputHash)mismatch=true;
            bool confirmed=delivery is {State:"回读一致",Aid:>0}&&!mismatch&&
                subs.Count(x=>x.Account==SampleAccount&&x.State=="accepted"&&x.Attempt==delivery.Attempt&&
                    x.Version==outputHash&&x.Aid==delivery.Aid&&x.Bvid!="")==1;
            if(delivery?.State=="回读一致"&&!confirmed)mismatch=true;
            received&=!mismatch&&!blocked;
            var completed=received&&outputHash!=null;
            var submission=confirmed?"模拟回读一致":mismatch&&delivery!=null?"模拟证据冲突":
                delivery!=null?"模拟"+delivery.State:subs.Any(x=>x.State=="accepted")?"模拟已受理":
                subs.Any()?"模拟待核对":"—";
            var intakeText=job?.State switch{
                "ready"=>"已接收","copying"=>"接收中","queued"=>"已排队","retry"=>"重试","review"=>"待核对",
                null=>cell?.Local==true?"清单有库存":"—",_=>"待核对"};
            var renderText=mismatch?"待核对":render?.State switch{
                "completed"=>"已完成","running"=>"渲染中","queued" or "ready"=>"排队中",
                null=>cell?.Rendered==true?"清单有成片":"—",_=>"待核对"};
            var waitText=wait?.State??(watch!=null?"收件"+watch.Status:pending?"镜像"+mirror!.State:"—");
            var gapText=cell?.Kind??(gap==null?"未核实":gap.Kind);
            bool uncertain=legacy.Any(x=>PossiblySame(x,show,n));
            // An accepted receipt is history, not a current publication or membership check.
            bool archiveReview=hasArchive&&cell?.NeedsAttention==true&&(cell.State!="清单未见"||confirmed);
            bool review=held||delivery?.State is "成片证据不符" or "待核实" or "已拒绝"||
                delivery?.State.StartsWith("需核实",StringComparison.Ordinal)==true||archiveHeld||mismatch||uncertain||renderText=="待核对"||
                archiveReview;
            bool subscribed=rule.Includes(n);
            bool can=enabled&&subscribed&&!review&&route!=null&&gap!=null&&candidates.Contains(n)&&wait?.State=="待接收"&&
                job==null&&delivery==null&&!subs.Any()&&watch==null&&!pending;
            bool receiving=watch!=null||pending||job?.State is "queued" or "copying" or "retry";
            bool rendering=render?.State is "queued" or "running" or "ready";
            bool active=control.Intent=="simulation"&&!review&&(
                enabled&&receiving||preparing&&mode.Render&&rendering||
                delivery!=null&&!confirmed&&(delivery.State=="待回读"||uploading));
            var next=blocked?"审核已剔除，核实限制":mismatch?"核对关联证据":archiveHeld?"补齐档案并核对归属":uncertain?"核对旧回执":
                held?"人工核对，勿重投":archiveReview?cell!.Action:review?"核对处理记录，勿重投":
                confirmed?"模拟回读完成，不代表线上公开":
                delivery!=null?"查看模拟投递":completed?"核验成片":
                (receiving||rendering)&&!active?"核对暂停、模式与权限":
                job!=null?"查看处理记录":pending||watch!=null?"等待后台处理":
                !subscribed?"未订阅 · 仅观察":can?"核对线路和样片授权":cell?.Kind=="已有"?"核对已有记录":
                route==null?(mapped.Contains(n)?"核对字幕与版本":"联搜并核准分集"):gap==null?"补充独立缺集证据":"核对运行模式、时效与权限";
            rows.Add(new(n,route,options[n].Count(),cell?.Source==true,gapText,waitText,
                wait?.Failures??job?.Failures??mirror?.Failures??0,
                wait?.RetryAt??(job?.State=="retry"?job.Due:pending?mirror?.Retry:null),
                intakeText,renderText,submission,archiveHeld?"待核对":cell?.State??"未核实",
                cell?.Membership??"未核实",job?.Id??0,rid,received,completed,can,can&&options[n].Any(x=>x.Attachment),review,next){
                    Subscribed=subscribed,Origin=wrongOrigin?"归属待核":origin?.Provider??"—",
                    Position=cell?.Proposed is {} proposed?$"{cell.Current?.ToString()??"未入"} → {proposed}":"—",
                    Active=active
                });
        }
        DeskMetric Metric(string name,Func<DeskRow,bool> condition){
            var matching=rows.Where(condition).ToArray();
            return new(name,matching.Length,matching.LastOrDefault()?.Episode??0);
        }
        DeskMetric[] metrics=[Metric("已核准来源",r=>r.Route!=null),Metric("站点",r=>r.Listed),
            Metric("本地库存",r=>inventory.GetValueOrDefault(r.Episode)?.Local==true),
            Metric("成片库存",r=>inventory.GetValueOrDefault(r.Episode)?.Rendered==true),
            Metric("档案在审",r=>r.Archive=="在审"),
            Metric("缺口",r=>r.Gap=="缺口"),Metric("新增",r=>r.Gap=="新增"),Metric("可投递",r=>r.CanReceive),
            Metric("本机副本",r=>r.Received),Metric("成片记录",r=>r.Completed),Metric("模拟回读",r=>r.Submission=="模拟回读一致"),
            Metric("档案公开",r=>r.Archive=="公开"),Metric("已入集",r=>inventory.GetValueOrDefault(r.Episode)?.Current>0)];
        var stamp=FeedKey(new{item,season,control.Intent,control.Generation,mode,status,work?.Stamp,
            rule,edition,subscriptionRevision=SubscriptionRevision(show,season),policy=BatchPolicy(show,season),options=options.SelectMany(g=>g),gaps=gaps.Values.OrderBy(g=>g.Episode),
            rev=MigrationTable("mirror_access")?MirrorRevision(show):0,rows});
        return new(show,season,item.Local,control.Intent,control.Generation,status,stamp,rows.ToArray(),metrics);
    }

    public SourceRoute[] DeskSelection(DeskReport preview,int[] episodes,bool mirror){
        var ids=episodes.ToArray();
        if(ids.Length is <1 or >200||ids.Distinct().Count()!=ids.Length)
            throw new InvalidOperationException("请选择 1–200 个不同分集。");
        var fresh=ReadDesk(preview.Show,preview.Season);
        if(!fresh.Matches(preview))
            throw new InvalidOperationException("清单或任务状态已变化，请刷新重选。");
        var selected=fresh.Rows.Where(r=>ids.Contains(r.Episode)).ToArray();
        if(selected.Length!=ids.Length||selected.Any(r=>!(mirror?r.CanMirror:r.CanReceive)))
            throw new InvalidOperationException("所选集缺少可用线路、独立缺集凭据或授权，整批未登记。");
        return selected.Select(r=>r.Route!).ToArray();
    }
}
