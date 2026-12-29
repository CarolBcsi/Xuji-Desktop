using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("Xuji-Animeko-");
RuntimePaths.TestDirectory=root.FullName;
int total=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception("FAIL "+name);
    Console.WriteLine($"PASS {++total} {name}");
}
void Denied(Action run,string name){
    try{run();}catch(InvalidOperationException){Check(true,name);return;}throw new Exception(name);
}
HttpResponseMessage Response(string payload,string mime="application/json"){
    var res=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(payload,Encoding.UTF8,mime)};
    res.Headers.ETag=new("\"release-1\"");
    return res;
}
const string title="星港假期";
const string site="AK-aniwatch";
const int subject=402913;
const string web="""
    {"schemaVersion":2,"mediaSources":[{"id":"aniwatch","factoryId":"json-api","version":1,
    "arguments":{"name":"天星","searchConfig":{"baseUrl":"https://www.aniwatch.top","headers":{"X-Unused":"secretMarker"},
    "search":{"request":{"url":"https://www.aniwatch.top/api/animes?q={keyword}&page={page}&limit={pageSize}","method":"GET"},
    "selectItems":"$.data.list[*]","selectName":"$.title","selectId":"$.id","subjectUrlTemplate":"https://www.aniwatch.top/anime/{id}"},
    "subject":{"request":{"method":"GET","url":"https://www.aniwatch.top/api/animes/{id}/episodes"},
    "episodes":{"selectEpisodes":"$.data[*]","selectSort":"$.number","selectType":""}}}}}]}
    """;
const string feeds="""
    {"schemaVersion":2,"mediaSources":[{"id":"nyaa-land","factoryId":"rss","version":1,"arguments":{
    "name":"星港订阅","searchConfig":{"searchUrl":"https://nyaa.land/?page=rss&q={keyword}&c=0_0&f=0"}}}]}
    """;
try{
    using var db=new Store(RuntimePaths.Database);
    var old=db.SourceProviders();
    var prior=db.Control();
    if(args is ["--public",string folder,string publicTitle,..]&&args.Length is >=4 and <=12){
        var rules=AnimekoRule.Groups.SelectMany(group=>AnimekoRule.Parse(group,File.ReadAllBytes(Path.Combine(folder,group+".json"))))
            .ToDictionary(r=>r.Key);
        var requested=args.Skip(3).Distinct().Select(x=>rules[x]).ToArray();
        if(requested.Any(rule=>!rule.Ready||AnimekoApi.RiceApi(rule)))throw new InvalidOperationException("仅允许匿名公开目录。");
        await Parallel.ForEachAsync(requested,new ParallelOptions{MaxDegreeOfParallelism=2},async (rule,token)=>{
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(16));
            using var measured=new PublicReader();
            using var http=new CatalogClient(measured);
            try{
                var words=publicTitle.Split('|');
                string[] names=words.Length>=3?words[..^1]:words;
                int year=words.Length>=3?int.Parse(words[^1]):0;
                var found=await Store.FetchAnimekoEpisodes(http,rule,names[0],names,1,year,()=>{},budget.Token);
                Console.WriteLine($"{rule.Id} {measured.Summary} 正片数 {found.Length}，最高 {found.LastOrDefault()}");
            }catch(Exception e)when(e is not OutOfMemoryException){
                Console.WriteLine($"{rule.Id} {measured.Summary} {e.GetType().Name} {(e is InvalidDataException?e.Message:"")}");
            }
        });
        return;
    }
    if(args is [string directory]&&directory!="--rotation"){
        var official=new Handler(r=>Response(File.ReadAllText(Path.Combine(directory,Path.GetFileName(r.RequestUri!.AbsolutePath)))));
        var full=await AnimekoUpstreamSync.RunAsync(true,default,official);
        var live=db.SourceProviders().Where(x=>x.IsAnimekoRule).ToArray();
        Console.WriteLine(full.Message);
        Console.WriteLine(string.Join(",",live.Where(x=>!x.CanLookup).Select(x=>x.Id+" "+x.SubscriptionState)));
        Check(full is {Ok:true,Web:23,Api:2,Rss:2,Total:27,Ready:24,Added:27}&&official.Count==2,"官方双目录清洗后登记和三个非活动条目");
        Check(live.Length==27&&live.All(x=>!x.Enabled&&!x.DownloadAllowed&&x.Profile==null),"官方目录不增设授权或写入请求模板");
        var rice=live.Single(p=>p.Id=="AK-xifan-dongman-next").Subscription!;
        Check(db.ReviewProvider("api.xifanacg.com").Id==Store.FlowId("xfdmnext"),
            "同站订阅不占用下载目录的暂停复核名额");
        var fakeRice=new Handler(r=>{
            if(r.RequestUri!.IdnHost!="api.xifanacg.com"||r.Method!=HttpMethod.Post)throw new Exception("稀饭请求不符");
            return r.RequestUri.AbsolutePath switch{
                "/rest/v1/rpc/search_animes"=>Response("""[{"id":"7201","title":"星港假期"}]"""),
                "/rest/v1/rpc/get_anime_detail"=>Response("""{"episodes":[{"kind":"main","episode_number":"6"},{"kind":"ova","episode_number":"8"}]}"""),
                _=>throw new Exception("意外地址")
            };
        });
        using var riceClient=new HttpClient(fakeRice);
        var episodes=await Store.FetchAnimekoEpisodes(riceClient,rice,title,[title],1,2026,()=>{},default);
        Check(episodes is [6]&&fakeRice.Count==2,"稀饭两份规则复用本地查询，排除 OVA");
        await VerifyRss.Run(db,Check);
        return;
    }
    var isolated=await AnimekoUpstreamSync.RunAsync(false,default);
    Check(isolated.State=="isolated","隔离环境不会主动请求公网");
    var listing=new Handler(r=>{
        if(r.RequestUri is not {IdnHost:"sub.creamycake.org",Scheme:"https",Query:"",IsDefaultPort:true} uri||
            r.Method!=HttpMethod.Get||r.Headers.Contains("Cookie")||r.Headers.Authorization!=null)throw new Exception();
        return Response(uri.AbsolutePath switch{"/v1/css1.json"=>web,"/v1/bt1.json"=>feeds,_=>throw new Exception()});
    });
    var status=await AnimekoUpstreamSync.RunAsync(true,default,listing);
    Check(status is {Ok:true,Total:2,Added:2,Updated:0,Ready:2}&&listing.Count==2,"JSON 与 RSS 原子登记");
    var all=db.SourceProviders();
    Check(db.Control()==prior&&all.Take(old.Length).SequenceEqual(old),"现有来源顺序、启用状态、授权、流程代次保持不变");
    Check(all.Skip(old.Length).All(p=>p.IsAnimekoRule&&!p.DownloadAllowed&&!p.Enabled&&!p.SupportsDownload&&p.CanLookup),"订阅默认停用，无下载授权");
    Check(!JsonSerializer.Serialize(all).Contains("secretMarker")&&db.ReadAnimekoRules().Values.All(r=>r.Config==""),"不保存或返回任何远端密钥");
    var busy=new Handler(r=>throw new Exception("不应请求"));
    Check((await AnimekoUpstreamSync.RunAsync(false,default,busy)).State=="cached"&&busy.Count==0,"十二小时内复用结果");
    var again=new Handler(r=>r.Headers.IfNoneMatch.Single().Tag=="\"release-1\""?
        new(HttpStatusCode.NotModified):throw new Exception());
    Check((await AnimekoUpstreamSync.RunAsync(true,default,again)) is {Ok:true,Added:0,Updated:0,Retired:0}&&again.Count==2,"两份订阅均支持条件更新");
    db.EnableSource(site,true);
    Denied(()=>db.SetSourceDownload(site,true),"仅查集不能授予下载");
    var show=db.TrackManualSubject(new(new(subject,title,title,0,2026),2,"","TV","中国","",JapanOrigin.Other));
    Denied(()=>db.PinSource(show,1,site),"查集来源不能代替收片来源");
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    if(args is ["--rotation"]){
        const string fallback="AK-nyaa-land",nextTitle="远海纪行";
        db.EnableSource(fallback,true);
        var nextShow=db.TrackManualSubject(new(new(subject+10,nextTitle,nextTitle,0,2026),2,"","TV","日本","",JapanOrigin.Japan));
        var report=db.ReadRouteReview(show,1);
        db.ApplyRouteOrder(db.PreviewRouteOrder(report,report.Sources.OrderByDescending(p=>p.Id==site).Select(p=>p.Id).ToArray(),""));
        var planned=db.AnimekoTargets(DateTimeOffset.UtcNow);
        Check(planned.Length==2&&planned[0].Row.Id==show&&planned[0].Provider==db.SourceProviders().Single(p=>p.Id==site)&&
            db.SeasonProviders(show,1)[0] is {Id:site,Rank:1}&&planned[0].Provider.Rank>1,
            "本季顺序决定先后，但请求保留全局来源身份");
        db.StartDrill();
        int failedCalls=0,successfulCalls=0;
        HttpMessageHandler Offline()=>new CatalogTransport(new Handler(request=>{
            if(request.RequestUri?.Scheme!="https"||request.Headers.Contains("Cookie")||request.Headers.Authorization!=null)
                throw new Exception("离线目录请求不允许携带凭据");
            if(request.RequestUri.Host=="www.aniwatch.top"){
                failedCalls++;
                return new(HttpStatusCode.BadGateway){RequestMessage=request};
            }
            if(request.RequestUri.Host!="nyaa.land"||!Uri.UnescapeDataString(request.RequestUri.Query).Contains(nextTitle))
                throw new Exception("兜底目录只应请求尚未查过的作品");
            successfulCalls++;
            return Response($"<rss><channel><item><title>【发布】 {nextTitle} - 03 [1080p]</title></item></channel></rss>","application/rss+xml");
        }),CatalogRequestPolicy.Shared);
        await db.RunAnimekoCatalogBatch(db.Control().Generation,default,Offline);
        var now=DateTimeOffset.UtcNow;
        var firstRows=db.AnimekoObservations(planned[0].Row,1,subject,now);
        var secondRows=db.AnimekoObservations(planned[1].Row,1,subject+10,now);
        Check(failedCalls==1&&successfulCalls==1&&firstRows is [{Source:site,Status:"目录返回 HTTP 502",Episodes.Length:0}]&&
            secondRows is [{Source:fallback,Episodes:[3]}],"第一站异常只记首部，未查询的作品切换至同一季的下一个授权站");
        var skipped=await db.ProbeAnimekoAsync(nextShow,1,site,default,busy);
        Check(skipped.Deferred&&busy.Count==0&&db.AnimekoObservations(planned[1].Row,1,subject+10,now).Length==1,
            "共享退避不发请求、不写入其他作品的失败记录");
        var summary=db.Events().First(x=>x.Kind=="ANIMEKO_CATALOG").Detail;
        Check(summary.Contains("订阅查集 2 部，已核实 1 部")&&summary.Contains("改用可用目录 1 部")&&summary.Contains("HTTP 502"),
            "诊断区分真实查询、目录服务故障和同批换站");
        db.Stop();
        return;
    }
    db.StartDrill();
    var owner=db.Shows().Single(x=>x.Id==show);
    db.SaveProof(owner,1,subject,[new(1,1,"2022-01-01"),new(6,6,"2099-12-03")],[]);
    var selected=db.AnimekoTargets(DateTimeOffset.UtcNow);
    Check(selected.Length==1&&selected[0].Provider.Id==site,"只对启用且已追踪的作品排查集任务");
    const string search="""{"data":{"list":[{"id":"17","title":"星港假期"},{"id":"18","title":"星港假期 第二季"},{"id":"9/../../","title":"星港假期"}]}}""";
    const string parts="""{"data":[{"number":3},{"number":"4"},{"number":"5.5"},{"number":7},{"number":6},{"number":4}]}""";
    var reads=new Handler(r=>{
        if(r.RequestUri!.Host!="www.aniwatch.top"||r.Method!=HttpMethod.Get||r.Headers.Contains("Cookie"))throw new Exception();
        return Response(r.RequestUri.AbsolutePath switch{"/api/animes"=>search,"/api/animes/17/episodes"=>parts,_=>throw new Exception()});
    });
    var result=await db.ProbeAnimekoAsync(show,1,site,default,reads);
    Check(result.Episodes is [3,4]&&reads.Count==2,"唯一同季作品，正片去重，排除未播、非法及小数集号");
    Check(db.WatchCounts()[show] is {SourceLatest:4,UpdatedThrough:4,TotalEpisodes:null},"无总集数时进度取真实来源，未把已见数冒充总集数");
    Check(db.SourceOptions(show,1).Length==0&&db.SourceCandidates(show,1).Length==0,"分集目录不能生成下载链接或绑定");
    Check(db.AnimekoTargets(DateTimeOffset.UtcNow).Length==0&&
        (await db.ProbeAnimekoAsync(show,1,site,default,busy)).Episodes is [3,4]&&busy.Count==0,"手动和自动查集共用有效期");
    var stale=db.SourceProviders().Single(p=>p.Id==site);
    var oldControl=db.Control();
    db.Stop();
    Check(!db.SaveAnimekoObservation(owner,1,subject,oldControl,stale,result),"停止后丢弃原代次的晚到回应");
    const string metaSite="AK-nyaa-land",metaHost="nyaa.land";
    db.EnableSource(metaSite,true);
    void History(string sql,params object[] args){
        using var conn=new SqliteConnection("Data Source="+RuntimePaths.Database);
        conn.Open();
        using var q=conn.CreateCommand();
        q.CommandText=sql;
        for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$"+i,args[i]);
        q.ExecuteNonQuery();
    }
    db.StartDrill();
    var since=DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds();
    db.PauseCatalogResponse(metaHost,new(403,true,false,null));
    History("""
        UPDATE online_watch_hold SET since=$0 WHERE host=$1;
        UPDATE online_watch_probe SET since=$0,due=$0+3601 WHERE host=$1;
        INSERT OR REPLACE INTO online_watch_review_turn VALUES(0,$0+7200);
        INSERT INTO events(at,kind,detail) VALUES($2,'ONLINE_WATCH_HOLD',$1||' · HTTP 403');
        INSERT INTO animeko_observation VALUES($3,$4,1,$5,$6,'[]',0,$0+3600,'来源暂停');
        """,since,metaHost,DateTimeOffset.FromUnixTimeSeconds(since).ToString("O"),metaSite,show,subject,title);
    Task<SourceHoldReview?> Review(Handler h)=>db.ReviewDueCatalogAsync(true,db.Control(),default,h);
    var metadataCheck=new Handler(req=>{
        if(req.Method!=HttpMethod.Get||req.RequestUri?.IdnHost!=metaHost||req.RequestUri.AbsolutePath!="/"||
           !req.RequestUri.Query.Contains("page=rss")||req.Headers.Authorization!=null||req.Headers.Contains("Cookie"))
            throw new Exception("不应访问订阅以外的内容或使用身份");
        return Response("<rss><channel><item><title>[组] 星港假期 - 05 [1080p]</title><enclosure url='https://example.invalid/no'/></item></channel></rss>","application/rss+xml");
    });
    Check(await Review(metadataCheck) is {Resumed:true,SourceId:metaSite}&&metadataCheck.Count==1&&
        !db.OnlineWatchHolds().Contains(metaHost)&&!db.SourceDownloadAllowed(metaSite),"旧版仅查集来源凭匹配的暂停、作品观测和时间恢复，不跟随附件、不开放下载");
    Check(await Review(busy)==null&&busy.Count==0,"已复核来源不能重复领取");
    db.PauseCatalogResponse(metaHost,new(456,true,true,null));
    Check(db.WatchHostStatuses().Single(x=>x.Host==metaHost).CatalogReview=="pending"&&
        await Review(busy)==null,"新拒绝纳入查集时钟，冷却期不请求");
    void AgeBy(int seconds)=>History("""
        UPDATE online_watch_hold SET since=since-$0;
        UPDATE online_watch_probe SET since=since-$0,due=due-$0;
        UPDATE online_watch_public_review SET since=since-$0;
        UPDATE online_watch_catalog_limit SET since=since-$0;
        UPDATE online_watch_review_turn SET due=due-$0 WHERE id=1;
        """,seconds);
    AgeBy(3700);
    var refused=new Handler(req=>{
        var response=new HttpResponseMessage(HttpStatusCode.Forbidden){RequestMessage=req};
        response.Headers.TryAddWithoutValidation("Retry-After","7200");
        return response;
    });
    Check(await Review(refused) is {Resumed:false}&&refused.Count==1&&
        db.WatchHostStatuses().Single(x=>x.Host==metaHost) is {CatalogFailures:1,CatalogReview:"pending"} later&&
        later.ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(119),"匿名复查拒绝，保留服务端更长等待");
    AgeBy(7300);
    var auth=new Handler(req=>{
        var response=new HttpResponseMessage(HttpStatusCode.Forbidden){RequestMessage=req};
        response.Headers.TryAddWithoutValidation("WWW-Authenticate","Basic realm=fixture");
        return response;
    });
    Check(await Review(auth) is {Resumed:false}&&auth.Count==1,"需要登录时不继续申请");
    AgeBy(86401);
    Check(await Review(busy)==null&&busy.Count==0&&db.OnlineWatchHolds().Contains(metaHost),
        "认证暂停不会被旧迁移重复开启");
    db.PauseCatalogResponse("www.aniwatch.top",new(403,true,true,null));
    AgeBy(3700);
    var searchCheck=new Handler(req=>{
        if(req.Method!=HttpMethod.Get||req.RequestUri?.IdnHost!="www.aniwatch.top"||
           req.Headers.Contains("Cookie")||req.Headers.Authorization!=null)
            throw new Exception("不应请求其他入口");
        return Response(search);
    });
    Check(await Review(searchCheck) is {Resumed:true,SourceId:site}&&searchCheck.Count==1&&
        !db.SourceDownloadAllowed(site)&&db.OnlineWatchHolds().Contains(metaHost),
        "只查集的 JSON 目录用一次题名核对恢复，其他暂停不受影响");
    db.Stop();
    db.EnableSource(metaSite,false);
    db.EnableSource(site,false);
    Check(db.WatchCounts()[show].SourceLatest==null,"停用后立即移除进度贡献");
    db.EnableSource(site,true);
    var titles=Store.AnimekoNames([title,"ホリデー"],1,2026);
    Check(SourceMatching.Classify(title+" ホリデー (2026)",titles,1,2026)=="精确"&&
        SourceMatching.Classify(title+" ホリデー (2024)",titles,1,2026)!="精确"&&
        SourceMatching.Classify(title+" 第二季 ホリデー (2026)",titles,1,2026)!="精确","双语标题只接受同季已知别名组合且年份一致");
    var conflict=new Handler(r=>Response(search.Replace("9/../../","19")));
    using var http=new HttpClient(conflict);
    Check((await Store.FetchAnimekoEpisodes(http,stale.Subscription!,title,[title],1,2026,()=>{},default)).Length==0&&conflict.Count==1,
        "不同作品编号同名时不访问详情");
    var rss=new Handler(r=>Response("<rss><channel><item><title>[组] 星港假期 - 05 [1080p]</title></item></channel></rss>","application/rss+xml"));
    using var xmlClient=new HttpClient(rss);
    var feed=db.ReadAnimekoRules()["AK-nyaa-land"];
    Check((await Store.FetchAnimekoEpisodes(xmlClient,feed,title,[title],1,2026,()=>{},default)) is [5]&&rss.Count==1,"RSS 只查同季更新");
    Check((await Store.FetchAnimekoEpisodes(xmlClient,feed,title,[title],2,2026,()=>{},default)).Length==0&&rss.Count==1,
        "无第二季别名时不作跨季猜测");
    var invalid=new Handler(r=>Response(r.RequestUri!.AbsolutePath.Contains("css1")?web.Replace("天星","悄悄改名"):"{}"));
    var failed=await AnimekoUpstreamSync.RunAsync(true,default,invalid);
    Check(!failed.Ok&&db.SourceProviders().Single(p=>p.Id==site)==stale,"单份损坏回滚全部目录，保留已启用来源");
    var denied=new Handler(r=>Response(r.RequestUri!.AbsolutePath.Contains("css1")?web.Replace("www.aniwatch.top","bad.example"):feeds));
    var adapted=await AnimekoUpstreamSync.RunAsync(true,default,denied);
    Check(adapted is {Ok:true,Total:2,Ready:1}&&db.SourceProviders().Single(p=>p.Id==site) is {CanLookup:false,Enabled:false},
        "域名变化撤下未知规则，不发请求");
    Denied(()=>db.EnableSource(site,true),"未适配目录拒绝启用");
    var dropped=new Handler(r=>Response(r.RequestUri!.AbsolutePath.Contains("css1")?web.Replace("aniwatch","replacement"):feeds));
    var retired=await AnimekoUpstreamSync.RunAsync(true,default,dropped);
    Check(retired is {Retired:1,Added:1}&&db.SourceProviders().Single(p=>p.Id==site).SubscriptionState=="上游已移除","撤源保留身份和用户排序");
    var limited=new Handler(r=>{
        var x=new HttpResponseMessage(HttpStatusCode.TooManyRequests);x.Headers.RetryAfter=new(TimeSpan.FromHours(4));return x;
    });
    status=await AnimekoUpstreamSync.RunAsync(true,default,limited);
    Check(status.RetryAfter>DateTimeOffset.UtcNow.AddHours(3)&&limited.Count==1&&
        !(await AnimekoUpstreamSync.RunAsync(true,default,busy)).Ok&&busy.Count==0,"手动检查同样遵守 Retry-After");
    Console.WriteLine($"Animeko catalog {total} passed");
}finally{
    SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
       root.Name.StartsWith("Xuji-Animeko-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
}
sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> answer):HttpMessageHandler {
    public int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();Interlocked.Increment(ref Count);return Task.FromResult(answer(request));
    }
}

sealed class PublicReader():DelegatingHandler(Store.PublicCatalogTransport()){
    public string Summary="";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        if(request.RequestUri?.Scheme!="https"||request.Method!=HttpMethod.Get||request.Content!=null||
            request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))throw new Exception("公开目录限定");
        var res=await base.SendAsync(request,token).ConfigureAwait(false);
        Summary+=$"{(int)res.StatusCode} {res.Content.Headers.ContentType?.MediaType} ";
        return res;
    }
}
