using System.Net;
using System.Text;
using System.Text.Json;
using Xuji.Core;

public static class AnimeFlowUpstreamTests {
    sealed class FixtureHandler:HttpMessageHandler {
        public string Index="";
        public int Calls;
        public Dictionary<string,string> Rules=new(StringComparer.Ordinal);
        public HttpStatusCode Status=HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Interlocked.Increment(ref Calls);
            var path=request.RequestUri!.AbsolutePath;
            var content=path.EndsWith("/index.json",StringComparison.Ordinal)?Index:Rules.GetValueOrDefault(Path.GetFileName(path),"");
            return Task.FromResult(new HttpResponseMessage(Status){RequestMessage=request,Content=new StringContent(content,Encoding.UTF8,"application/json")});
        }
    }
    static FixtureHandler Fixtures(string rikaVersion="1.0",string rikaLine="A")=>new(){
        Index="[{\"name\":\"七色动漫\",\"version\":\"1.0\",\"path\":\"seven.json\",\"updateTime\":\"1791033941970\",\"api\":\"1\"},{\"name\":\"AGE动漫\",\"version\":\""+rikaVersion+"\",\"path\":\"age.json\",\"updateTime\":1791033941970,\"api\":\"1\"}]",
        Rules=new Dictionary<string,string>(StringComparer.Ordinal){
            ["seven.json"]="{\"name\":\"七色动漫\",\"version\":\"1.0\",\"lineList\":\"A\"}",
            ["age.json"]="{\"name\":\"AGE动漫\",\"version\":\""+rikaVersion+"\",\"lineList\":\""+rikaLine+"\"}"
        }
    };
    public static async Task Run(string temp,Action<bool,string> check){
        string root=Path.Combine(temp,"animeflow-upstream");
        var bundle=AnimeFlowUpstreamTracker.BundledSources();
        var cold=new FixtureHandler{Index=JsonSerializer.Serialize(bundle,JsonSerializerOptions.Web)};
        string empty=Path.Combine(temp,"animeflow-new-installation");
        await AnimeFlowUpstreamTracker.SyncAsync(empty,cold,reuseUnchanged:true);
        check(cold.Calls==1&&AnimeFlowUpstreamTracker.ReadLatestSources(empty).SequenceEqual(bundle),
            "首次自动检查与内置来源完全相符，只请求一次公开索引");
        var first=await AnimeFlowUpstreamTracker.SyncAsync(root,Fixtures());
        check(first.SourceCount==2&&first.FirstSync&&first.ChangedSources.Length==2,"AnimeFlow 初次同步固定上游 JSON 规则");
        check(File.Exists(Path.Combine(root,"snapshots",first.SnapshotId,"seven.json"))&&AnimeFlowUpstreamTracker.NeedsCheck(root,DateTimeOffset.UtcNow.AddSeconds(1),TimeSpan.FromHours(1))==false,"AnimeFlow 快照完成后发布原子指针并记录轮询时间");
        var unchanged=await AnimeFlowUpstreamTracker.SyncAsync(root,Fixtures());
        check(!unchanged.FirstSync&&unchanged.ChangedSources.Length==0&&first.SnapshotId==unchanged.SnapshotId,"AnimeFlow 相同上游规则不重复报变更");
        var warm=Fixtures();
        var reused=await AnimeFlowUpstreamTracker.SyncAsync(root,warm,reuseUnchanged:true);
        check(warm.Calls==1&&reused.SnapshotId==first.SnapshotId,"自动复核整份目录未变，只请求索引");
        var partial=Fixtures("1.1","B");
        var updated=await AnimeFlowUpstreamTracker.SyncAsync(root,partial,reuseUnchanged:true);
        check(partial.Calls==2,"只拉取更新的规则和目录，未变化的来源复用已核验快照");
        check(updated.ChangedSources.SequenceEqual(["AGE动漫"])&&updated.SnapshotId!=first.SnapshotId,"AnimeFlow 版本与线路规则变化被精确识别");
        var cached=AnimeFlowUpstreamTracker.ReadLatestSources(root);
        check(cached.Length==2&&cached.Single(x=>x.Name=="AGE动漫").Version=="1.1","AnimeFlow 仅从完整本地快照读取目录");
        var visible=AnimeFlowUpstreamTracker.DisplaySources(root);
        check(visible.Take(2).SequenceEqual(cached)&&visible.Count(x=>x.Name=="AGE动漫")==1&&visible.Any(x=>x.Name=="量子资源网")&&
            AnimeFlowUpstreamTracker.ReadLatestSources(root).SequenceEqual(cached),"旧缓存保留顺序并显示新版来源，不改写原快照");
        var v3=Fixtures();
        v3.Index=v3.Index.Replace("\"api\":\"1\"","\"api\":\"3\"").Replace("1791033941970","1891033941970");
        var apiDir=Path.Combine(temp,"api3");
        await AnimeFlowUpstreamTracker.SyncAsync(apiDir,v3);
        var current=AnimeFlowUpstreamTracker.DisplaySources(apiDir);
        check(current.Length==2&&current.All(e=>e.Api=="3"),"上游 API 3 可以登记，较新的完整目录不恢复已下架条目");
        v3.Index=v3.Index.Replace("\"api\":\"3\"","\"api\":\"99\"");
        try{await AnimeFlowUpstreamTracker.SyncAsync(apiDir,v3);check(false,"拒绝未知 API");}
        catch(InvalidDataException){check(AnimeFlowUpstreamTracker.ReadLatestSources(apiDir).SequenceEqual(current),"未知 API 不覆盖有效快照");}
        var rulePath=Path.Combine(root,"snapshots",updated.SnapshotId,"age.json");var ruleBytes=File.ReadAllBytes(rulePath);
        File.WriteAllText(rulePath,"tampered");
        try{AnimeFlowUpstreamTracker.ReadLatestSources(root);check(false,"AnimeFlow 目录读取校验规则摘要");}
        catch(InvalidDataException){check(true,"AnimeFlow 目录读取校验规则摘要");}
        File.WriteAllBytes(rulePath,ruleBytes);
        var pointer=File.ReadAllText(Path.Combine(root,"latest.json"));var bad=Fixtures();bad.Status=HttpStatusCode.ServiceUnavailable;
        try{await AnimeFlowUpstreamTracker.SyncAsync(root,bad);check(false,"上游失败不覆盖已发布快照");}catch(HttpRequestException){check(File.ReadAllText(Path.Combine(root,"latest.json"))==pointer,"上游失败不覆盖已发布快照");}
        var malicious=Fixtures();malicious.Index=malicious.Index.Replace("seven.json","../escape.json",StringComparison.Ordinal);
        try{await AnimeFlowUpstreamTracker.SyncAsync(Path.Combine(temp,"animeflow-reject"),malicious);check(false,"拒绝上游路径越界");}catch(InvalidDataException){check(true,"拒绝上游路径越界");}
        var redirect=Fixtures();redirect.Status=HttpStatusCode.Redirect;
        try{await AnimeFlowUpstreamTracker.SyncAsync(Path.Combine(temp,"animeflow-redirect"),redirect);check(false,"拒绝上游重定向");}catch(InvalidDataException){check(true,"拒绝上游重定向");}
    }
}
