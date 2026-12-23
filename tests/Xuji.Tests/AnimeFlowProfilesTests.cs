using Xuji.Core;
using System.Text.Json;

public static class AnimeFlowProfilesTests
{
    public static Task Run(string temp,Action<bool,string> check)
    {
        const string htmlConfig = """
            {
              "name":"中文源","baseUrl":"https://example.invalid/",
              "searchUrl":"https://example.invalid/list?q={keyword}",
              "searchList":"//div[@id='results'] /div /div",
              "searchName":"/div /div[2] /h5 /a","searchLink":"/div /div[2] /h5 /a"
            }
            """;
        const string apiConfigs = """
            [
              {"name":"嵌套列表","searchMode":"api","searchApiConfig":{
                "request":{"method":"GET","url":"https://example.invalid/find","query":{"vod_name":"{keyword}","limit":"24","pageSize":"48"}},
                "listPath":"$.info.rows[*]","namePath":"$.vod_name","sourcePath":"$.vod_id"}},
              {"name":"根层列表","searchMode":"api","searchApiConfig":{
                "request":{"method":"POST","url":"https://example.invalid/query","headers":{"apikey":"public-test"},
                  "bodyType":"json","body":{"search_term":"{keyword}","page_number":1,"items_per_page":24}},
                "listPath":"$[*]","namePath":"$.title","sourcePath":"$.id"}}
            ]
            """;
        var p = AnimeFlowProfiles.Parse(htmlConfig).Single();
        check(AnimeFlowProfiles.SearchUrl(p,"星 空&?") == "https://example.invalid/list?q=%E6%98%9F%20%E7%A9%BA%26%3F","AnimeFlow encode UTF8 keyword");
        const string row = """<div><div><div></div><div><h5><A href='/detail/12'> 星&amp;<b>海</b></A></h5></div></div></div>""";
        string body = "<div id=results><div><script>"+row+"</script><!--"+row+"--><img src=x>"+row+row+
            row.Replace("/detail/12","//else.invalid/x")+row.Replace("/detail/12","javascript:void(0)")+
            row.Replace("/detail/12","/x?token=test")+"</div></div>";
        check(AnimeFlowProfiles.ReadResults(p,body).SequenceEqual([new AnimeSearchHit("星&海","https://example.invalid/detail/12")]),
            "AnimeFlow scoped href/entity, script/comment excluded, deduplicated with same origin only");
        var text = p with { ListPath="//div[@class='video anim']",NamePath="/div[2] /text()",LinkPath="/a" };
        check(AnimeFlowProfiles.ReadResults(text,"""<div class="video anim"><a href="/13"></a><div></div><div>虹</div></div>""")
            .Single().Title == "虹","AnimeFlow text and link from separate nodes");
        var descendant = p with { ListPath="//div[contains(@class, 'anthology-tab')]/div",NamePath="//a",LinkPath="//a" };
        check(AnimeFlowProfiles.ReadResults(descendant,"<div class='anthology-tab active'><div><a href='/14'>雾港</a></div></div>")
            .Single()==new AnimeSearchHit("雾港","https://example.invalid/14"),"AnimeFlow upstream descendant and contains(@class) XPath");
        var profiles = AnimeFlowProfiles.Parse(apiConfigs);
        check(AnimeFlowProfiles.SearchUrl(profiles[0],"A+B") == "https://example.invalid/find?vod_name=A%2BB&limit=24&pageSize=48","AnimeFlow API static pagination and keyword parameters");
        check(AnimeFlowProfiles.ReadResults(profiles[0],"""{"info":{"rows":[{"vod_name":"夜","vod_id":12},{"vod_name":"无编号"}]}}""")
            .SequenceEqual([new AnimeSearchHit("夜","12")]),"AnimeFlow nested list and numeric source ID");
        string keyword = "夜\"雪\\霜";
        using var payload = JsonDocument.Parse(AnimeFlowProfiles.RequestBody(profiles[1],keyword));
        check(payload.RootElement.GetProperty("search_term").GetString() == keyword &&
            JsonSerializer.Serialize(profiles).Contains("public-test"),"AnimeFlow JSON body escaping and reviewed API header retention");
        check(AnimeFlowProfiles.ReadResults(profiles[1],"""[{"title":"霜","id":"ab-123"},{"title":"无效","id":"file://x"}]""")
            .Single() == new AnimeSearchHit("霜","ab-123"),"AnimeFlow root list and opaque ID");
        void Reject(Action run,string reason)
        {
            try { run(); } catch (InvalidDataException) { check(true,"AnimeFlow rejects "+reason); return; }
            check(false,"AnimeFlow rejects "+reason);
        }
        Reject(()=>AnimeFlowProfiles.ReadResults(profiles[1],"""[{"title":"夜","id":"88"},{"title":"夜 第二季","id":"88"}]"""),"one id with contradictory titles");
        Reject(()=>AnimeFlowProfiles.ReadResults(profiles[1],JsonSerializer.Serialize(Enumerable.Range(1,501).Select(i=>new{title="夜",id=i}))),"over 500 results");
        Reject(()=>AnimeFlowProfiles.Parse(apiConfigs.Replace("\"apikey\"","\"unused\"")),"unsupported API header");
        Reject(()=>AnimeFlowProfiles.Parse(htmlConfig.Replace("{keyword}","x")),"missing keyword");
        Reject(()=>AnimeFlowProfiles.Parse(htmlConfig.Replace("/h5 /a","/h5 | //a")),"non-local selectors");
        Reject(()=>AnimeFlowProfiles.Parse(htmlConfig.Replace("https://","file://")),"non-web scheme");
        Reject(()=>AnimeFlowProfiles.Parse($"[{htmlConfig},{htmlConfig}]"),"duplicate profile names");
        Reject(()=>AnimeFlowProfiles.ReadResults(profiles[0],"""{"info":{}}"""),"schema drift");
        Reject(()=>AnimeFlowProfiles.ReadResults(p,string.Concat(Enumerable.Repeat("<div>",101))),"overdeep HTML");
        return Task.CompletedTask;
    }
}
