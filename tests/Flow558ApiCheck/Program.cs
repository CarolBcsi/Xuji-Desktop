using System.Net;
using System.Text;
using System.Text.Json;
using Xuji.Core;

var directory=args.Length==0?Path.Combine("src","Xuji.Core","FlowRules"):args.Single();
RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-flowapi-").FullName;
try{
    string Raw(string key)=>File.ReadAllText(Path.Combine(directory,key+".json"));
    AnimeProfile Profile(string key)=>AnimeFlowProfiles.Parse(Raw(key)).Single();
    static void Check(bool value,string text){if(!value)throw new Exception(text);}
    static void Reject(Action action,string reason){
        try{action();}catch(InvalidDataException){return;}
        throw new Exception(reason);
    }
    static SourceCandidate Hit(AnimeProfile p)=>new("show",1,Store.FlowId(p.Name),p.Name,"星港","42","精确",true);
    static string Voter(string provider)=>Store.DurationSite(new SourceRoute("show",1,1,Store.FlowId(provider),provider,"星港","",0,false));
    var votes=EpisodeDurationConsensus.Evaluate([new(Voter("次元城"),1420,"a"),new(Voter("milimili"),1420,"b"),new("FSDM",1480,"c")]);
    Check(Voter("次元城")==Voter("milimili")&&votes.Disputed&&votes.Sites==2,"shared player cannot outvote independent site");
    Console.WriteLine("PASS 共用的播放器和目录只算一个时长来源");
    foreach(var key in new[]{"cyc","milimili","lzizy","neosek"}){
        var p=Profile(key);
        Check(AnimeFlowProfiles.UpstreamLayouts[p.Name]==p,"embedded rule");
        Check(AnimeFlowProfiles.HasEpisodePages(p.Name)==(key!="neosek"),"embedded episode URL capability");
        string json=key switch{
            "lzizy"=>"""{"list":[{"vod_id":42,"vod_name":"星港"}]}""",
            "neosek"=>"""{"data":{"items":[{"id":"work-42","title":"星港"}]}}""",
            _=>"""{"data":[{"id":42,"name_cn":"星港"}]}"""
        };
        var fake=new Handler(json);
        using var client=new HttpClient(fake);
        var search=await Store.ReadSearchAsync(client,p,"星港",default);
        var result=AnimeFlowProfiles.ReadResults(p,search).Single();
        Check(result.Title=="星港"&&result.Link==(key=="neosek"?"https://neosek.ai/anime/work-42":"42"),"search hit");
        var request=fake.Url;
        if(key is "cyc" or "milimili"){
            Check(request=="https://bgmapi.anibt.net/v0/search/subjects?limit=20&offset=0"&&fake.Verb=="POST","catalog origin");
            using var doc=JsonDocument.Parse(fake.Body);
            Check(doc.RootElement.GetProperty("keyword").GetString()=="星港"&&doc.RootElement.GetProperty("filter").GetProperty("type")[0].GetInt32()==2,"typed JSON");
            Check(AnimeFlowProfiles.DetailUrl(p,"42")=="https://bgmapi.anibt.net/v0/episodes?subject_id=42&type=0&limit=100&offset=0","episodes GET");
            const string payload="""{"data":[{"sort":7.0,"subject_id":42,"type":0,"name_cn":"第1话"},{"sort":3,"name_cn":"无名"},{"sort":2.5},{"sort":0},{"type":1,"sort":4}]}""";
            var pages=new Dictionary<(string,int),string>();
            var line=AnimeFlowProfiles.ReadChapters(p,Hit(p),payload,pages).Single();
            Check(line.Episodes.SequenceEqual([3,7])&&pages.Count==2,"sort over title or index");
            string plugin=key=="cyc"?"cycani":"milimili";
            Check(pages[(line.Name,7)]==$"https://zakoway.com/play/42?plugin={plugin}&ep=7","plugin");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),payload.Replace(":42",":43"),null),"wrong subject");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),payload.Replace("7.0","3"),null),"duplicate");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),"""{"data":[{"name_cn":"第1话"}]}""",null),"missing sort");
        }else if(key=="lzizy"){
            Check(request=="https://lzizy.net/api.php/provide/vod/?ac=detail&wd=%E6%98%9F%E6%B8%AF"&&fake.Verb=="GET","Liangzi URL");
            Check(AnimeFlowProfiles.DetailUrl(p,"42")=="https://lzizy.net/api.php/provide/vod/?ac=detail&ids=42","detail id");
            const string body="""{"list":[{"vod_id":42,"vod_name":"星港","vod_play_from":"线路甲$$$线路乙","vod_play_url":"第02集$https://example.org/2.m3u8#预告$https://example.org/p.m3u8#第1集$https://example.org/1.m3u8$$$第2集$https://example.org/2.mp4"}]}""";
            var pages=new Dictionary<(string,int),string>();
            var lines=AnimeFlowProfiles.ReadChapters(p,Hit(p),body,pages);
            Check(lines.Length==2&&pages.Count==3&&pages[("线路乙",2)]=="https://example.org/2.mp4"&&pages[("线路甲",1)]=="https://example.org/1.m3u8","multiple roads");
            foreach(var bad in new[]{"http://example.org","https://a@example.org","https://localhost","//example.org","https://example.org:81"})
                Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),body.Replace("https://example.org",bad),null),"media URI");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),body.Replace("星港","星海"),null),"wrong title");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),body.Replace("42","43"),null),"wrong id");
            Reject(()=>AnimeFlowProfiles.ReadChapters(p,Hit(p),body.Replace("}]}","},{}]}"),null),"multiple works");
            Reject(()=>ProfileFrom(Raw(key).Replace("list[0]","list[2]")),"unexpected index");
        }else Check(request=="https://neosek.ai/api/v1/search?q=%E6%98%9F%E6%B8%AF&content_type=anime"&&fake.Verb=="GET"&&p.ChapterUrl=="","Neo search URL");
        static void ProfileFrom(string s)=>AnimeFlowProfiles.Parse(s);
        Reject(()=>ProfileFrom(Raw(key).Replace("User-Agent","X-Unknown-Header")),"unsafe header");
        Console.WriteLine("PASS "+p.Name+" 本地规则与模拟响应");
    }
}finally{Directory.Delete(RuntimePaths.TestDirectory,true);}

sealed class Handler(string response):HttpMessageHandler{
    internal string Url="",Verb="",Body="";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        if(req.Headers.UserAgent.Count!=1||req.Headers.UserAgent.Single().Product?.Name!="Xuji"||
            req.Headers.Accept.Single().MediaType!="application/json"||req.Headers.Contains("Cookie")||
            req.Method==HttpMethod.Post&&req.Content?.Headers.ContentType?.MediaType!="application/json")
            throw new Exception("unexpected headers");
        Url=req.RequestUri!.AbsoluteUri;
        Verb=req.Method.Method;
        if(req.Content!=null)Body=await req.Content.ReadAsStringAsync(ct);
        return new(HttpStatusCode.OK){Content=new StringContent(response,Encoding.UTF8,"application/json")};
    }
}
