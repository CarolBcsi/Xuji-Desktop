using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("Xuji-Animeko-Peer-");
RuntimePaths.TestDirectory=root.FullName;
int count=0;
void Check(bool ok,string detail){
    if(!ok)throw new Exception(detail);
    Console.WriteLine("PASS "+(++count)+" "+detail);
}
try{
    using var db=new Store(RuntimePaths.Database);
    _=db.SourceProviders();
    db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
    if(args is [string folder]){
        var list=new Mock(r=>File.ReadAllText(Path.Combine(folder,Path.GetFileName(r.AbsolutePath))));
        var report=await AnimekoUpstreamSync.RunAsync(true,default,list);
        var peers=db.AnimekoPeers();
        var ids=peers.Values.Where(p=>p.Provider!="").Select(p=>p.Source).Order().ToArray();
        Check(report is {Ready:24}&&peers.Count==27&&ids.SequenceEqual(new[]{
            "AK-2k-dongman","AK-dida-yingshi","AK-girigiri-ai-dongman","AK-lumanman","AK-qisefan","AK-xifan-dongman-next"
        })&&peers.Values.All(x=>!x.Eligible),"官方目录只识别六个受信对应站点，其余不因相似域名或品牌获得授权。命中 "+string.Join(",",ids));
        Check(!peers["AK-dongman-gongheguo"].Eligible&&peers["AK-xifan-dongman"].Provider=="",
            "别名主机、旧版稀饭与 API 不混合");
        foreach(var id in ids){
            var peer=peers[id];
            db.EnableSource(id,true);
            db.EnableSource(peer.Provider,true);
            db.SetSourceDownload(peer.Provider,true);
            Check(db.AnimekoPeers()[id] is {Eligible:true}&&!db.SourceDownloadAllowed(id),id+" 仅复用独立授权的本机正片源");
        }
        var twoK=db.SourceProviders().Single(p=>p.Id=="AK-2k-dongman").Subscription!;
        var local=db.SourceProviders().Single(p=>p.Id==peers[twoK.Id].Provider);
        var candidate=new SourceCandidate("Test",1,local.Id,local.Name,"星港假期","https://www.mutefun.tv/voddetail/25.html","精确",false);
        const string page="""
          <html><head><title>星港假期</title></head><body>
          <div class="module-tab"><div><div></div><div><span>主线</span></div></div></div>
          <div class="module-play-list"><a href="/vodplay/25-1-9.html">第4集</a></div></body></html>
          """;
        var preview=new Store.PeerEvidence(local,db.Control(),0){Lines=[new("主线",[4])]};
        preview.Note("主线",4,new("https://www.mutefun.tv/vodplay/25-1-9.html"));
        Check(Store.PeerPageMatches(preview,twoK,candidate,[],page,"主线",4)&&!candidate.Bound&&
              !Store.PeerPageMatches(preview,twoK,candidate with{Verdict="待确认"},[],page,"主线",4)&&
              !Store.PeerPageMatches(preview,twoK,candidate,[],page.Replace("25-1-9","25-1-8"),"主线",4),
              "通用解析仅为精确候选预览，不写入选定状态且拒绝同名不同片段");
        await GiriPeerTests.Verify(db,Check);
        return;
    }
    const string seven="AK-qisefan",extra="AK-animegarden";
    const string web="""
        {"schemaVersion":2,"mediaSources":[{"id":"qisefan","factoryId":"web-selector","version":2,
        "arguments":{"name":"七色番","tier":1,"searchConfig":{"searchUrl":"https://www.7sefun.top/vodsearch/-------------.html?wd={keyword}",
        "subjectFormatId":"indexed","selectorSubjectFormatIndexed":{"selectNames":".videos > .video .video-by","selectLinks":".videos > .video a.video-wrapper"},
        "channelFormatId":"index-grouped","selectorChannelFormatFlattened":{"selectChannelNames":".tabs span","selectEpisodeLists":"ul.list","selectEpisodesFromList":"li a"}}}}]}
        """;
    const string rss="""
        {"schemaVersion":2,"mediaSources":[{"id":"animegarden","factoryId":"rss","version":1,"arguments":{"name":"索引",
        "searchConfig":{"searchUrl":"https://api.animes.garden/feed.xml?page=1&pageSize=100&search={keyword}&type=动画"}}}]}
        """;
    const string title="星港假期 简中";
    const int subject=3123;
    const string search="""
        <div class="videos"><div class="video anim"><a class="video-wrapper" href="/voddetail/35.html"></a>
        <div>封面</div><div class="video-by">星港假期 简中</div></div></div>
        """;
    const string detail="""
        <html><head><title>《星港假期 简中》简介 - 七色番动漫视频网</title></head><body><div class="tabs"><span>主线 简中</span></div>
        <ul class="list"><li><a href="/vodplay/35-1-4.html">第3集</a></li><li><a href="/vodplay/35-1-6.html">第4集</a></li></ul>
        </body></html>
        """;
    var listing=new Mock(u=>u.AbsolutePath switch{"/v1/css1.json"=>web,"/v1/bt1.json"=>rss,_=>throw new Exception()});
    var loaded=await AnimekoUpstreamSync.RunAsync(true,default,listing);
    Check(loaded is {Ok:true,Ready:2},"隔离规则加载");
    db.EnableSource(seven,true);
    db.EnableSource(extra,true);
    var flow=Store.FlowId("七色动漫");
    db.EnableSource(flow,true);
    db.SetSourceDownload(flow,false);
    var show=db.TrackManualSubject(new(new(subject,title,title,0,2025),2,"","TV","日本","",JapanOrigin.Japan));
    db.SetPermission(show,"download",true);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    var row=db.Shows().Single(x=>x.Id==show);
    var site=db.SourceProviders().Single(p=>p.Id==seven);
    var native=db.SourceProviders().Single(p=>p.Id==flow);
    var sample=site.Subscription!;
    Check(!db.AnimekoPeers()[seven].Eligible&&Store.AnimekoPair(site,native)&&
        !Store.AnimekoPair(site,native with{Id=Store.FlowId("AGE动漫")})&&
        !Store.AnimekoPair(site,native with{Profile=native.Profile! with{BaseUrl="https://example.invalid/"}})&&
        !Store.AnimekoPair(site with{Subscription=sample with{Version=3}},native)&&
        !Store.AnimekoPair(site with{Subscription=sample with{Pattern=sample.Pattern.Replace("www.","mirror.")}},native),
        "拒绝同名不同 ID、自定义规则、新版本和替换域名");
    Check(Store.PeerWork(sample,new("https://www.7sefun.top/voddetail/35.html"))!=null&&
        Store.PeerWork(sample,new("https://www.7sefun.top/voddetail/35.html?x"))==null&&
        Store.PeerWork(sample,new("https://www.7sefun.top/vodplay/35-1-2.html"))==null&&
        Store.PeerWork(sample,new("https://other.example/voddetail/35.html"))==null,"明确作品 ID，不接受播放页、参数或外域");
    bool Unbound()=>db.SourceCandidates(show,1).Length==0&&db.SourceOptions(show,1).Length==0;
    async Task<AnimekoObservation> Observe(string page=detail,string cards=search,bool automatic=true,Action? after=null){
        var mock=new Mock(u=>u.AbsolutePath switch{
            "/vodsearch/-------------.html"=>cards,
            "/voddetail/35.html"=>page,
            _=>throw new Exception("不应访问正片或其它站")
        });
        using var http=new HttpClient(mock);
        var result=await db.CheckAnimeko(row,subject,1,site,()=>{if(mock.Count>=2)after?.Invoke();},http,default,automatic);
        Check(mock.Count is >0 and <=2,"搜索和详情最多各一次，"+result.Status);
        return result;
    }
    Check((await Observe()).Episodes is [3,4]&&Unbound(),"无正片授权仅返回目录");
    db.Stop();db.SetSourceDownload(flow,true);db.StartDrill();
    Check(db.AnimekoPeers()[seven] is {Enabled:true,DownloadAllowed:true,Eligible:true},"两侧启用、下载仍归正片源");
    Check((await Observe(automatic:false)).Episodes is [3,4]&&Unbound(),"手工查集永不写绑定");
    Check((await Observe(detail.Replace("星港假期","异名作品"))).Episodes is [3,4]&&Unbound(),"原生详情标题冲突不绑定");
    Check((await Observe(detail.Replace("/vodplay/35-","/vodplay/36-"))).Episodes.Length==0&&Unbound(),"作品 ID 不同不绑定");
    Check((await Observe(cards:search+search.Replace("35.html","37.html"))).Episodes.Length==0&&Unbound(),"同名两条独立作品时不取第一条");
    Check((await Observe(detail+"<p>正在验证浏览器</p>")).Episodes.Length==0&&Unbound(),"站点要求验证不会变成可用正片");
    db.SaveProof(row,1,subject,[],[new SourceCheck("其他站","ok","ok",2){Selected=[3,4],ExactTitle=title}]);
    Check(db.AnimekoTargets(DateTimeOffset.UtcNow).Single().Provider.Id==seven,"无关站点成功不能抑制同作品目标站查询");
    var afHit=Store.ReadSourceHits(native,search).Single();
    Check(afHit.Title==title&&afHit.Link=="https://www.7sefun.top/voddetail/35.html","原生搜索与订阅同一作品");
    var proofHit=new SourceCandidate(show,1,flow,native.Name,afHit.Title,afHit.Link,"精确",true);
    var afPack=Store.ReadPublicEpisodes(proofHit,detail);
    Check(afPack.Lines is [{Name:"七色线路 1",Episodes:[3,4]}],"原生详情独立核实两集");
    var linked=await Observe();
    var hit=db.SourceCandidates(show,1).SingleOrDefault();
    Check(linked.Episodes is [3,4]&&hit is {Verdict:"精确",Bound:true}&&hit.Source==flow&&
        db.SourceOptions(show,1).Length==0,"双重身份、线路和集号核准后只绑定 AF，不伪造媒体或分集");
    var refresh=new Mock(u=>u.AbsolutePath=="/voddetail/35.html"?detail:throw new Exception("拒绝播放"));
    var saved=await db.RefreshOnlineEpisodesCoreAsync(hit!,true,refresh,default,db.Control().Generation,[]);
    var routes=db.SourceOptions(show,1);
    Check(saved.Status=="ok"&&routes.Length==2&&routes.All(x=>x.Source==flow&&x.Line=="七色线路 1"),
        "由既有授权线路原生查集后生成正片选项");
    var exactProof=new SourceCheck(native.Name,"ok","ok",2){ExactTitle=title,Line="七色线路 1",Selected=[3,4]};
    db.SaveProof(row,1,subject,[],[exactProof with{Line="七色线路 2"}]);
    Check(db.AnimekoTargets(DateTimeOffset.UtcNow).Single().Provider.Id==seven,"旧线路不作为当前去重依据");
    db.SaveProof(row,1,subject,[],[exactProof]);
    Check(db.AnimekoTargets(DateTimeOffset.UtcNow).Single().Provider.Id==extra,"核准当前正片源后轮换下一站，避免重复查询");
    Check(db.AnimekoTargets(DateTimeOffset.UtcNow.AddHours(7)).Single().Provider.Id==seven,"过期的线路不抑制复核");
    db.Stop();
    var current=routes.Single(r=>r.Episode==4);
    var target=await db.ResolvePlayPageAsync(current,default,(u,ct)=>u.AbsolutePath=="/voddetail/35.html"?
        Task.FromResult(detail):throw new Exception("禁止访问播放页"));
    Check(target.AbsolutePath=="/vodplay/35-1-6.html","显示第 4 集匹配真实槽位 6，不推算播放地址");
    db.BindSource(hit!,false);
    db.StartDrill();
    Check((await Observe()).Episodes is [3,4]&&db.SourceCandidates(show,1).Single().Bound==false,
        "手动解除后不会被同站匹配再次绑定");
    Console.WriteLine($"Animeko peer {count} passed");
}finally{
    SqliteConnection.ClearAllPools();
    RuntimePaths.TestDirectory=null;
    if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
       root.Name.StartsWith("Xuji-Animeko-Peer-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
}
sealed class Mock(Func<Uri,string> body):HttpMessageHandler{
    public int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(request.RequestUri is not {Scheme:"https"} uri||request.Headers.Contains("Cookie"))throw new Exception("未许可请求");
        ++Count;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            RequestMessage=request,Content=new StringContent(body(uri),Encoding.UTF8,
            uri.Host is "sub.creamycake.org" or "m3u8.girigirilove.com"?"application/json":"text/html")
        });
    }
}
