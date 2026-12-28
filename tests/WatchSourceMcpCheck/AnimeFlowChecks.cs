using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    sealed class FlowHandler(string age,string version="1.1.0",HttpStatusCode status=HttpStatusCode.OK):HttpMessageHandler {
        int calls;
        internal int AppCalls;
        internal HttpStatusCode AppResponse=HttpStatusCode.OK;
        internal bool AppTimeout;
        internal Dictionary<string,(int Id,string Body)> AppFiles=new[]{"7sefun","age","girigiri","xfdmnext"}
            .Select((name,i)=>(name,i)).ToDictionary(x=>x.name+".json",x=>(x.i+1,File.ReadAllText("src/Xuji.Core/FlowRules/"+x.name+".json")));
        HttpResponseMessage ApplicationResponse(HttpRequestMessage r){
            Interlocked.Increment(ref AppCalls);
            if(r.RequestUri is not {Scheme:"https",Host:"api.github.com",IsDefaultPort:true} u||
                r.Headers.Authorization!=null||r.Headers.Contains("Cookie")||r.Method!=HttpMethod.Get||r.Content!=null)
                throw new Exception("非公开应用目录请求");
            if(AppTimeout)throw new TaskCanceledException();
            const string root="/repos/openAnimeFlow/AnimeFlow/";
            string body;
            if(u.PathAndQuery==root+"contents/assets/plugins?ref=main")
                body=JsonSerializer.Serialize(AppFiles.Select(x=>new {name=x.Key,type="file",path="assets/plugins/"+x.Key,
                    size=Encoding.UTF8.GetByteCount(x.Value.Body),sha=x.Value.Id.ToString("D40"),download_url="https://example.invalid"}));
            else{
                if(r.Headers.Accept.Single().MediaType!="application/vnd.github.raw+json")throw new Exception("未使用固定原始文件格式");
                body=AppFiles.Values.Single(x=>u.PathAndQuery==root+"git/blobs/"+x.Id.ToString("D40")).Body;
            }
            var res=new HttpResponseMessage(AppResponse){RequestMessage=r,Content=new StringContent(body,Encoding.UTF8,"application/json")};
            if(AppResponse==HttpStatusCode.TooManyRequests)res.Headers.RetryAfter=new(TimeSpan.FromHours(3));
            return res;
        }
        internal int Calls=>calls;
        internal TaskCompletionSource? Block;
        internal TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action? During;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            if(r.RequestUri?.Host=="api.github.com")return ApplicationResponse(r);
            Interlocked.Increment(ref calls);
            if(r.RequestUri is not {Scheme:"https",Host:"raw.githubusercontent.com",IsDefaultPort:true} uri||
                !uri.AbsolutePath.StartsWith("/openAnimeFlow/animeFlow-assets/refs/heads/main/plugins/",StringComparison.Ordinal)||
                r.Headers.Authorization!=null||r.Headers.Contains("Cookie")||r.Method!=HttpMethod.Get||r.Content!=null)
                throw new Exception("意外请求");
            Started.TrySetResult();
            if(Block!=null)await Block.Task.WaitAsync(ct);
            var body=Path.GetFileName(uri.AbsolutePath) switch{
                "index.json"=>JsonSerializer.Serialize(new[]{
                    new{name="AGE动漫",path="age.json",version,updateTime=1891033941970L,api="1"},
                    new{name="新星站",path="new.json",version="1.0",updateTime=1891033941970L,api="1"}}),
                "age.json"=>age,
                "new.json"=>"""{"name":"新星站","version":"1.0","api":"1","script":"not executable","searchUrl":"https://example.invalid"}""",
                _=>throw new Exception("非目录规则")
            };
            if(uri.AbsolutePath.EndsWith("index.json",StringComparison.Ordinal))During?.Invoke();
            var res=new HttpResponseMessage(status){RequestMessage=r,Content=new StringContent(body,Encoding.UTF8,"application/json")};
            if(status==HttpStatusCode.TooManyRequests)res.Headers.RetryAfter=new(TimeSpan.FromHours(2));
            return res;
        }
    }

    static void VerifyUpstream(Store db,CreatorWorkspace pane,bool live,bool automatic){
        static void Assert(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
        var empty=JsonSerializer.SerializeToElement(new{});
        CreatorReply Refresh(HttpMessageHandler handler)=>Complete(pane.RefreshAnimeFlowSources(new("refresh_animeflow_sources",empty),handler));
        JsonElement Sources()=>JsonSerializer.SerializeToElement(pane.HandleMcpSourceControl(new("list_sources",empty))!.Snapshot,JsonSerializerOptions.Web);
        var initial=db.SourceProviders();
        Assert(RuntimePaths.TestDirectory!=null&&!CreatorProfile.Exists&&db.Control().Intent=="stopped","使用临时资料目录，无账号和任务");
        if(live){
            var result=automatic?Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,new SourceNetwork(true))):
                (AnimeFlowSyncResult)Refresh(new SourceNetwork(true)).Snapshot!;
            Console.WriteLine(result.Message);
            Assert(result is {Ok:true,SourceCount:>0,Compatible:>0},"实际公开上游同步");
            var coverage=AnimeFlowCoverage.Read(db.SourceProviders());
            Console.WriteLine(JsonSerializer.Serialize(coverage));
            Assert(coverage.Directory==result.SourceCount&&coverage.Distinct==coverage.Directory+coverage.Application-coverage.Shared&&
                Sources().GetProperty("animeFlowCoverage").GetProperty("distinct").GetInt32()==coverage.Distinct,
                "MCP 与软件的应用内置、动态来源和去重统计一致");
            Assert(db.SourceProviders().Where(x=>x.DownloadAllowed).Select(x=>x.Id).SequenceEqual(initial.Where(x=>x.DownloadAllowed).Select(x=>x.Id)),
                "实网仅验证固定上游，没有新增下载授权");
            return;
        }
        string raw=File.ReadAllText("src/Xuji.Core/FlowRules/age.json");
        string Rule(string version="1.1.0",string host="https://www.agedm.io/",string list="//section[@class='catalog']"){
            var doc=JsonNode.Parse(raw)!;
            doc["version"]=version;doc["baseUrl"]=host;doc["searchList"]=list;
            doc["searchName"]="/a/text()";doc["searchLink"]="/a";
            return doc.ToJsonString();
        }
        string age=initial.Single(p=>p.Name=="AGE动漫").Id;
        db.SetSourceDownload(age,true);
        db.MoveSource(age,-1);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        var prior=db.SourceProviders();
        var guard=new FlowHandler(Rule());
        var invalid=Complete(pane.RefreshAnimeFlowSources(new("refresh_animeflow_sources",JsonSerializer.SerializeToElement(new{url="https://localhost/"})),guard));
        Assert(!invalid.Ok&&guard.Calls==0,"MCP 拒绝任意地址");
        db.StartDrill();
        try{
            var generation=db.Control();
            var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler=new FlowHandler(Rule()){Block=blocked};
            var process=AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,handler);
            handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            try{
                Assert(AnimeFlowUpstreamSync.IsRunning&&Sources().GetProperty("animeFlowSyncRunning").GetBoolean()&&
                    !Refresh(guard).Ok&&guard.Calls==0,"后台同步可观测，多个入口不重复请求");
            }finally{blocked.TrySetResult();}
            var synced=Complete(process);
            Assert(synced.Application is {State:"synced",SourceCount:4,Added:0,Changed:0,Removed:0,Compatible:4}&&handler.AppCalls==5,
                "应用内置目录首次独立校验四个文件，未跟随外部链接");
            Assert(synced is {Ok:true,Applied:1,SourceCount:2,Added:1,Unsupported:1}&&handler.Calls==3&&db.Control()==generation,
                "同一 Prepare 代次独立核对目录和映射");
            var result=db.SourceProviders();
            var row=result.Single(p=>p.Id==age);
            var html="""<section class="catalog"><a href="/detail/99">星港</a></section>""";
            Assert(Store.ReadSourceHits(row,html).Single() is {Title:"星港",Link:"https://www.agedm.io/detail/99"}&&
                Store.LookupAddress(row,"星港")==Store.LookupAddress(prior.Single(x=>x.Id==age),"星港")&&
                Store.ReadSourceHits(row,html.Replace("/detail/99","https://example.invalid/")).Length==0,"映射实际用于搜索结果，固定请求与同站链接约束保持");
            var oldPage="""<div id="cata_video_list"><div><div><div><div></div><div><h5><a href="/detail/8">海潮</a></h5></div></div></div></div></div>""";
            Assert(Store.ReadSourceHits(row,oldPage).Single() is {Title:"海潮",Link:"https://www.agedm.io/detail/8"},
                "同站点灰度发布旧页面时，用同一份响应匹配内置选择器");
            Assert(result.Single(x=>x.Name=="新星站") is {Enabled:false,DownloadAllowed:false,Profile:null}&&
                prior.All(x=>result.Any(y=>y.Id==x.Id&&y.Rank==x.Rank&&y.DownloadAllowed==x.DownloadAllowed&&y.Enabled==x.Enabled&&y.Profile==x.Profile)),
                "新来源默认关闭，授权、顺序、既有适配不变");
            var read=Sources();
            var summary=read.GetProperty("animeFlowCoverage");
            Assert(summary.GetProperty("directory").GetInt32()==2&&summary.GetProperty("application").GetInt32()==4&&
                summary.GetProperty("distinct").GetInt32()==5&&summary.GetProperty("shared").GetInt32()==1&&
                summary.GetProperty("autoReceive").GetInt32()==4&&read.GetProperty("sources").EnumerateArray()
                    .Single(x=>x.GetProperty("name").GetString()=="新星站").GetProperty("animeFlowAdapter").GetProperty("search").ValueKind==JsonValueKind.False,
                "未适配新来源计入目录、不计入可用通道");
            Assert(read.GetProperty("animeFlowSync").GetProperty("applied").GetInt32()==1&&
                read.GetProperty("sources").EnumerateArray().Single(x=>x.GetProperty("id").GetString()==age).GetProperty("activeSearchVersion").GetString()=="1.1.0"&&
                !read.GetRawText().Contains("example.invalid"),"MCP 回读实际生效版本，不输出远端脚本或链接");
            var again=Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,guard));
            Assert(again.State=="cached"&&again.NextCheckAt-again.LastSuccessAt==TimeSpan.FromHours(12)&&guard.Calls==0&&guard.AppCalls==0,
                "12 小时内自动循环复用已核验快照");
            var bad=Refresh(new FlowHandler(Rule("1.1.1","https://example.invalid/"),"1.1.1"));
            Assert(bad.Snapshot is AnimeFlowSyncResult {Applied:0,Unsupported:2}&&db.SourceProviders().Single(x=>x.Id==age).ActiveSearchVersion=="1.1.0",
                "拒绝跨域规则并保留上次有效的搜索映射");
            var expression=Refresh(new FlowHandler(Rule("1.1.2",list:"//section | //script"),"1.1.2"));
            Assert(expression.Snapshot is AnimeFlowSyncResult{Applied:0,Unsupported:2},"拒绝任意 XPath");
        }finally{db.Stop();}
        var during=new FlowHandler(Rule("1.1.3"),"1.1.3"){During=()=>{using var other=new Store(RuntimePaths.Database);other.StartDrill();other.Stop();}};
        Assert(Refresh(during).Snapshot is AnimeFlowSyncResult{State:"deferred"}&&db.SourceProviders().Single(x=>x.Id==age).ActiveSearchVersion=="1.1.0",
            "等待响应时运行代次变更，禁止覆盖");
        var recovered=Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,guard));
        Assert(recovered.Ok&&recovered.Applied==1&&guard.Calls==0&&db.SourceProviders().Single(x=>x.Id==age).ActiveSearchVersion=="1.1.3",
            "切代后下一轮可用已校验快照恢复，不重发网络请求");
        var error=Refresh(new FlowHandler(Rule(),status:HttpStatusCode.ServiceUnavailable));
        var failure=db.AnimeFlowSyncStatus();
        Assert(!error.Ok&&failure.State=="failed"&&failure.NextCheckAt>DateTimeOffset.UtcNow.AddMinutes(14)&&
            !Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,guard)).Ok&&guard.Calls==0,
            "上游 503 保留快照并暂缓自动复查");
        db.SaveAnimeFlowFailure(db.Control(),failure with{AttemptedAt=DateTimeOffset.UtcNow.AddMinutes(-16),NextCheckAt=DateTimeOffset.UtcNow.AddMinutes(-1)});
        var retry=new FlowHandler(Rule("1.1.3"),"1.1.3");
        Assert(Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,retry)).Ok&&retry.Calls==1&&retry.AppCalls==1,
            "短期等待结束后重新请求索引，不把旧快照误报为恢复");
        var baseline=db.SourceProviders();
        var rice=baseline.Single(x=>x.Name=="xfdmnext");
        var changed=new FlowHandler(Rule());
        changed.AppFiles.Remove("xfdmnext.json");
        changed.AppFiles["age.json"]=(5,Rule("2.0.0","https://example.invalid/"));
        changed.AppFiles["app-new.json"]=(6,"""{"name":"应用新增站","version":"1.0","api":"1","script":"not executable"}""");
        Assert(Refresh(changed).Snapshot is AnimeFlowSyncResult{Ok:true,Application:{State:"synced",Added:1,Changed:1,Removed:1}}&&changed.AppCalls==3,
            "应用内置规则新增、更新及撤下并行反映，仅拉变化的两个文件");
        var revised=db.SourceProviders();
        Assert(revised.Single(x=>x.Id==rice.Id) is {AnimeFlowAdapter.Origin:"retained",Enabled:true,DownloadAllowed:true}&&
            revised.Single(x=>x.Name=="应用新增站") is {AnimeFlowAdapter:{Origin:"application",Search:false},Enabled:false,DownloadAllowed:false}&&
            revised.Single(x=>x.Id==age) is {AnimeFlowAdapter:{ApplicationCompatible:false,ApplicationVersion:"2.0.0"}}&&
            baseline.All(x=>revised.Any(y=>y.Id==x.Id&&y.Rank==x.Rank&&y.Profile==x.Profile&&y.Enabled==x.Enabled&&y.DownloadAllowed==x.DownloadAllowed)),
            "应用撤下不改原权限，新来源无授权，不兼容应用更新不覆盖本机解析");
        var malformed=new FlowHandler(Rule());malformed.AppFiles["../bad.json"]=(8,Rule());
        Assert(Refresh(malformed).Snapshot is AnimeFlowSyncResult{Ok:true,Application.State:"failed"}&&
            db.SourceProviders().Single(x=>x.Id==rice.Id).AnimeFlowAdapter?.Origin=="retained",
            "应用路径异常保留最后一次完整应用清单，动态目录继续");
        Assert(Refresh(new FlowHandler(Rule()){AppTimeout=true}).Snapshot is AnimeFlowSyncResult{Ok:true,Application.State:"timeout"}&&
            db.SourceProviders().Single(x=>x.Id==rice.Id).AnimeFlowAdapter?.Origin=="retained","应用目录单独超时不阻塞主来源");
        var returned=new FlowHandler(Rule());
        Assert(Refresh(returned).Snapshot is AnimeFlowSyncResult{Ok:true,Application:{State:"synced",Added:1,Changed:1,Removed:1}}&&
            db.SourceProviders().Single(x=>x.Id==rice.Id) is {AnimeFlowAdapter.Origin:"application",Enabled:true,DownloadAllowed:true}&&
            db.SourceProviders().Single(x=>x.Name=="应用新增站").AnimeFlowAdapter?.Origin=="retained",
            "原应用来源回归后仍使用同一编号，保留已撤下的新来源");
        var held=new FlowHandler(Rule()){AppResponse=HttpStatusCode.TooManyRequests};
        var guarded=new FlowHandler(Rule());
        Assert(Refresh(held).Snapshot is AnimeFlowSyncResult{Ok:true,Application.State:"limited"}&&
            db.AnimeFlowSyncStatus().Application?.RetryAfter>DateTimeOffset.UtcNow.AddMinutes(179)&&Refresh(guarded).Ok&&
            guarded.AppCalls==0&&guarded.Calls==3,"应用 API 限制不影响独立动态目录，手动刷新仍遵守其等待时间");
        var recorded=db.AnimeFlowSyncStatus();
        db.SaveAnimeFlowFailure(db.Control(),recorded with{Application=recorded.Application! with{RetryAfter=DateTimeOffset.UtcNow.AddMinutes(-1)}});
        var appRetry=new FlowHandler(Rule());
        var restored=Complete(AnimeFlowUpstreamSync.RunAsync(false,CancellationToken.None,appRetry));
        Assert(restored is {Ok:true,Application.State:"synced"}&&appRetry.AppCalls==1&&appRetry.Calls==0&&
            restored.SnapshotId==recorded.SnapshotId&&restored.NextCheckAt==recorded.NextCheckAt,
            "应用限频结束后单独回查，不重复请求动态目录或推迟其下次更新时间");
        var local=JsonNode.Parse(raw)!;local["searchList"]="//div[@id='local']";
        db.ImportAnimeProfiles(local.ToJsonString());
        var manual=Refresh(new FlowHandler(Rule()));
        Assert(manual.Snapshot is AnimeFlowSyncResult {Preserved:1,Applied:0}&&
            db.SourceProviders().Single(x=>x.Id==age) is {ActiveSearchVersion:"",Profile.ListPath:"//div[@id='local']",
                AnimeFlowAdapter:{Search:false,Episodes:false,AutoReceive:false}},
            "手动规则优先于自动更新");
        var limited=Refresh(new FlowHandler(Rule(),status:HttpStatusCode.TooManyRequests));
        Assert(!limited.Ok&&db.AnimeFlowSyncStatus().RetryAfter>DateTimeOffset.UtcNow.AddMinutes(119)&&
            !Refresh(guard).Ok&&guard.Calls==0,"429 遵守 Retry-After，手动操作不能绕过");
        Assert(!CreatorProfile.Exists&&db.Jobs().Count==0&&!db.Submissions().Any(),"未触发登录、下载或投稿");
    }
}
