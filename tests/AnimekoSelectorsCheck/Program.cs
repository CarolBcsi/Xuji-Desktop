using System.Text.Json;
using System.Text.RegularExpressions;
using Xuji.Core;

// These parsers must remain read-only, including when looking up line exclusions.
RuntimePaths.TestDirectory=Path.Combine(Path.GetTempPath(),"xuji-animeko-selectors-"+Guid.NewGuid().ToString("N"));
int count=0;
void Check(bool result,string description){
    if(!result)throw new InvalidOperationException(description);
    ++count;
    Console.WriteLine("PASS "+description);
}
bool Rejected(Action action){
    try{action();return false;}catch(InvalidDataException){return true;}
}
static JsonElement Sample(string query="https://catalog.example/search/{keyword}",string site="",
    string selector=".card > a[href^='/detail/']",string type="a",string pattern="/detail/{value}")=>
    JsonSerializer.SerializeToElement(new {
        searchUrl=query,rawBaseUrl=site,subjectFormatId=type,
        selectorSubjectFormatA=new{selectLists=selector,preferShorterName=true},
        selectorSubjectFormatIndexed=new{selectNames="#results .card .label",selectLinks="#results .card a.cover"},
        selectorSubjectFormatJsonPathIndexed=new{selectNames="$.list[*].name",selectLinks="$.list[*].id",linkTemplate=pattern},
        channelFormatId="index-grouped",selectorChannelFormatFlattened=new{
            selectChannelNames="#tabs .tab > span:first-child",selectEpisodeLists="ul.list",
            selectEpisodesFromList="li a[href*='/play/']",matchChannelName="",matchEpisodeSortFromName="(a+)+$"}
    });
var source=Sample();
var searchUrl=new Uri("https://catalog.example/search/23");
var page=new Uri("https://catalog.example/detail/1");
var card="""
    <script>document.write("<div class='card'><a href='/detail/3'>假</a></div>")</script>
    <base href="https://other.example"><div class="media card">
    <a href="/detail/1" title="星港">星港 全12集</a>
    <a href="/detail/1">星港</a><a href="/detail/1?token=private">带参数</a>
    <a href="/detail/../../../private">越界</a><a href="/detail/%2f%2fother.example">转义</a>
    <a href="https://other.example/detail/4">跨站</a><a href="/ad/1">广告</a>
    <span><a href="/detail/2">非直接子代</a></span>
    </div>
    """;
Check(AnimekoSelectors.Supported(source)&&AnimekoSelectors.Search(source,searchUrl,card) is [{Title:"星港",Link:"https://catalog.example/detail/1"}],
    "CSS 子代和属性前缀、短标题、同站链接与去重，忽略脚本及 base");
var broad=Sample(selector:".card a[href]");
Check(AnimekoSelectors.Search(broad,searchUrl,"""
    <div class="card"><a href="https://x@catalog.example/link">无效</a><a href="//evil.example/link">跨站</a>
    <a href="http://catalog.example/link">明文</a><a href="javascript:eval('x')">脚本</a><a href="#n">片段</a>
    <a href="https://catalog.example:777/path">端口</a><a href="/link">主站</a></div>
    """) is [{Title:"主站"}],"不信任第三方、脚本、明文、非默认端口或带认证地址");
Check(AnimekoSelectors.Search(broad,searchUrl,"<div class='card'><a href='/a'>A</a><a href='/a'>B</a></div>").Length==0,
    "冲突标题不返回歧义稿");
var indexed=Sample(type:"indexed");
var results="<section id='results'><div class='card'><i class='label'>星港</i><a class='cover' href='/detail/1'></a></div></section>";
Check(AnimekoSelectors.Search(indexed,searchUrl,results) is [{Title:"星港"}]&&
    Rejected(()=>AnimekoSelectors.Search(indexed,searchUrl,results.Replace("cover","empty"))),"索引式标题配对，数量不匹配禁止错位");
var api=Sample(type:"json-path-indexed");
var json="""{"list":[{"name":"丢号"},{"id":5},{"name":"星港","id":1},{"name":"转跳","id":"//other.example"},{"name":"穿越","id":".."}]}""";
Check(AnimekoSelectors.Search(api,searchUrl,json) is [{Title:"星港",Link:"https://catalog.example/detail/1"}],"JSON 响应按同一对象配对，拒绝任意链接代入");
Check(Rejected(()=>AnimekoSelectors.Search(api,searchUrl,"""{"list":[],"list":[]}"""))&&
    Rejected(()=>AnimekoSelectors.Search(api,searchUrl,new string('X',4*1024*1024+1))),"重复属性和超过 4 MiB 的响应被拒绝");
Check(!AnimekoSelectors.Supported(Sample(site:"https://other.example/"))&&
    !AnimekoSelectors.Supported(Sample(query:"https://127.0.0.1/{keyword}"))&&
    !AnimekoSelectors.Supported(Sample(query:"http://catalog.example/{keyword}"))&&
    !AnimekoSelectors.Supported(Sample(type:"json-path-indexed",pattern:"//evil.example/{value}"))&&
    !AnimekoSelectors.Supported(Sample(selector:"div:has(a)"))&&
    !AnimekoSelectors.Supported(Sample(selector:"a + script")),"拒绝明文、内网、跨站模板与未定义选择器");
const string tabs="<div id='tabs'><div class='tab'><span>主线</span><span>99</span></div><div class='tab'><span>备用</span></div></div>";
var eps=tabs+"""
    <ul class='list'><li><a href='/play/2'>第１２话</a></li><li><a href='/play/1'>第1集</a></li>
    <li><a href='/play/9'>第12.5话</a></li><li><a href='/play/13'>SP 13</a></li><li><a href='/play/99'>预告</a></li>
    <li><a href='https://evil.example/play/98'>第98集</a></li><li><a href='/play/1'>第1集</a></li></ul>
    <ul class='list'><li><a href='/play/4'>EP03</a></li><li><a href='/play/8'>第8話</a></li></ul>
    """;
Check(AnimekoSelectors.Episodes(source,page,eps) is [{Name:"主线",Episodes:[1,12]},{Name:"备用",Episodes:[3,8]}],
    "线路按组配对，集号以标签为准，过滤特别篇、小数集、跨站及重复链接");
Check(Rejected(()=>AnimekoSelectors.Episodes(source,page,eps.Replace("第１２话","第2话").Replace("/play/2","/play/1")))&&
    Rejected(()=>AnimekoSelectors.Episodes(source,page,eps.Replace("第１２话","第２话").Replace("href='/play/2'","href='/play/2' title='第3集'")))&&
    Rejected(()=>AnimekoSelectors.Episodes(source,page,eps.Replace(tabs,""))),"不合并冲突标签、相同链接不同集号或没有对应名称的线路");
Check(Rejected(()=>AnimekoSelectors.Search(source,new Uri("https://evil.example/search/23"),card))&&
      Rejected(()=>AnimekoSelectors.Episodes(source,new Uri("https://evil.example/detail/1"),eps)),
      "查询与详情均检查调用方提供的站点");
var mx=Sample(query:"https://www.880nnn.com/search/{keyword}");
var mxBody=eps.Replace("主线","高清").Replace("备用","主线路").Replace("/play/4","/play/32/4/1").Replace("/play/8","/play/33/4/8");
Check(AnimekoSelectors.Episodes(mx,new Uri("https://www.880nnn.com/detail/32/"),mxBody) is [{Name:"主线路",Episodes:[3]}]&&
    !Directory.Exists(RuntimePaths.TestDirectory),"只读复用 MX 高清线路黑名单并拒绝同站异作品编号");
var single=JsonSerializer.SerializeToElement(new{
    searchUrl="https://catalog.example/search/{keyword}",subjectFormatId="a",selectorSubjectFormatA=new {selectLists=".card a"},
    channelFormatId="no-channel",selectorChannelFormatNoChannel=new {selectEpisodes=".list li a"}
});
Check(AnimekoSelectors.Episodes(single,page,"<ul class='list'><li><a href='/play/7'>第7</a></li></ul>") is [{Name:"默认线路",Episodes:[7]}],
    "单线路与不带后缀的明确集号");
static JsonElement TabsConfig(string host,string channels,string lists,string elements,string links="")=>
    JsonSerializer.SerializeToElement(new {
        searchUrl=$"https://{host}/search?q={{keyword}}",subjectFormatId="a",selectorSubjectFormatA=new{selectLists="dl a"},
        channelFormatId="index-grouped",selectorChannelFormatFlattened=new{
            selectChannelNames=channels,selectEpisodeLists=lists,selectEpisodesFromList=elements,selectEpisodeLinksFromList=links}
    });
const string firstTab="#y-playList .module-tab-item:first-child span",playLists=".module-play-list-content";
var twoK=TabsConfig("www.mutefun.tv",firstTab,playLists,"a");
var twoKPage=new Uri("https://www.mutefun.tv/voddetail/112.html");
const string twoKHtml="""
    <div class="module"><div id="y-playList"><div class="module-tab-item tab-item"><span>网页专线</span>2</div>
    <div class="module-tab-item tab-item"><span>APP专线</span>1</div></div>
    <div id="panel1"><div><div class="module-play-list-content">
    <a href="/vodplay/112-1-1.html">第01集</a><a href="/vodplay/112-1-2.html">第02集</a>
    </div></div></div><div id="panel1"><div><div class="module-play-list-content"><a href="/vodplay/112-2-1.html">第99集</a></div></div></div></div>
    """;
Check(AnimekoSelectors.Episodes(twoK,twoKPage,twoKHtml) is [{Name:"网页专线",Episodes:[1,2]}],
    "2k 首标签规则仅使用相同序位的网页线路，不混入 APP 列表");
Check(Rejected(()=>AnimekoSelectors.Episodes(twoK,twoKPage,twoKHtml.Replace("<span>APP专线</span>","")))&&
    Rejected(()=>AnimekoSelectors.Episodes(twoK,twoKPage,twoKHtml.Replace("<div class=\"module-play-list-content\"><a","<div><a")))&&
    Rejected(()=>AnimekoSelectors.Episodes(twoK,twoKPage,twoKHtml.Replace("<span>APP专线</span>","<span>APP专线</span><span>第二标题</span>")))&&
    Rejected(()=>AnimekoSelectors.Episodes(TabsConfig("catalog.example",firstTab,playLists,"a"),page,twoKHtml)),
    "缺失标签、标签数量冲突和非指定主机都不能借首标签规则消除歧义");
var dili=TabsConfig("dilidili.io","span.pk_time","ul.clear","a span","a");
var diliPage=new Uri("https://dilidili.io/anime/star-ship/");
const string diliHtml="""
    <span class="pk_time"><a>在线</a></span>
    <ul class="clear"><li><a href="/watch/star-ship-ep02/"><span>第2集</span>星船 第2集</a></li>
      <li><a href="/watch/star-ship-ep1/"><span>第1集</span></a></li>
      <li><a href="/watch/star-ship-ep3/"><span>第5集</span></a></li>
      <li><a href="/watch/star-ship-s2-ep4/"><span>第4集</span></a></li>
      <li><a><span>第07期</span>暂无资源</a></li></ul>
    <ul class="m_pic clear"></ul><ul class="clear m_pic"><li><a href="/watch/star-ship-ep9/"><span>第9集</span></a></li></ul>
    """;
Check(AnimekoSelectors.Episodes(dili,diliPage,diliHtml) is [{Name:"在线",Episodes:[1,2]}],
    "嘀哩嘀哩只取作品与集号同时一致的链接，排除轮播推荐、跨季、错号和无资源项");
Check(Rejected(()=>AnimekoSelectors.Episodes(dili,diliPage,diliHtml.Replace("m_pic clear","clear")))&&
    Rejected(()=>AnimekoSelectors.Episodes(dili,diliPage,diliHtml.Replace("class=\"clear\"","class=\"m_pic clear\"")))&&
    Rejected(()=>AnimekoSelectors.Episodes(TabsConfig("catalog.example","span.pk_time","ul.clear","a span","a"),page,diliHtml)),
    "普通空线路、缺少正片列表或其他站均保持严格分组");
FeedChecks.Run(Check,Rejected);
if(args.Length==1){
    var bytes=File.ReadAllBytes(args[0]);
    var cleaned=AnimekoRule.Parse(AnimekoRule.Web,bytes);
    var website=cleaned.Where(x=>x.Type=="web-selector"&&x.Ready).ToArray();
    Check(website.Length==20&&cleaned.Count(x=>x.Type=="web-selector"&&x.State=="缺少 HTTPS")==1&&
        cleaned.Count(x=>x.Type=="web-selector"&&x.State=="不参与追番"&&!x.Ready&&x.Config=="")==2,
        "正式清洗只保留 20 个普通 HTTPS 网页条目，排除两条不参与追踪和一条明文规则");
    var feeds=Path.Combine(Path.GetDirectoryName(args[0])!,"bt1.json");
    if(File.Exists(feeds)){
        var rss=AnimekoRule.Parse(AnimekoRule.Feeds,File.ReadAllBytes(feeds));
        Check(rss.Length==2&&rss.All(x=>x.Ready&&x.Config==""&&x.SearchUrl("星港") is {Scheme:"https"}),
            "两份默认 RSS 的正式配置均能构造已授权主机的 HTTPS 关键词查询，不读取订阅中的请求体");
    }
    using var file=JsonDocument.Parse(bytes);
    var entries=file.RootElement.GetProperty("mediaSources").EnumerateArray()
        .Where(item=>item.GetProperty("factoryId").GetString()=="web-selector")
        .Select(item=>item.GetProperty("arguments").GetProperty("searchConfig")).ToArray();
    var approved=entries.Where(AnimekoSelectors.Supported).ToArray();
    Console.WriteLine($"官方订阅网页选择器 {entries.Length} 条，符合 HTTPS 与解析规则 {approved.Length} 条");
    Check(approved.Length==22&&entries.Except(approved).All(e=>e.GetProperty("searchUrl").GetString()!.StartsWith("http://",StringComparison.Ordinal)),
        "官方默认订阅所有 HTTPS 选择器可解析，HTTP 规则不启用");
    var jsonProfiles=approved.Where(x=>x.GetProperty("subjectFormatId").GetString()=="json-path-indexed").ToArray();
    int verified=0;
    foreach(var entry in jsonProfiles){
        var search=new Uri(entry.GetProperty("searchUrl").GetString()!.Replace("{keyword}","demo"));
        var hit=AnimekoSelectors.Search(entry,search,"""{"info":{"rows":[{"vod_name":"星港","vod_id":32}]},"list":[{"name":"星港","id":"32"}]}""").Single();
        var root=entry.TryGetProperty("rawBaseUrl",out var raw)&&raw.GetString() is {Length:>0} value?new Uri(value):search;
        var expected=entry.GetProperty("selectorSubjectFormatJsonPathIndexed").GetProperty("linkTemplate").GetString()!.Replace("{value}","32");
        if(hit.Title=="星港"&&new Uri(root,expected).AbsoluteUri==hit.Link)verified++;
    }
    Check(verified==5,"五个 JSON 路径响应与声明的详情模板逐一匹配");
    // Fixture writer for the small reviewed selector grammar. The selectors
    // stay in memory and are never written, logged or sent to an HTTP client.
    static string Markup(JsonElement section,string field,string contents,string href){
        var selector=section.GetProperty(field).GetString()!;
        var parts=selector.Replace(">"," ").Split(' ',StringSplitOptions.RemoveEmptyEntries);
        foreach(string part in parts.Reverse()){
            string token=part.Split('[')[0].Split(':')[0];
            string tag=Regex.Match(token,"^[a-z][a-z0-9]*").Value;
            if(tag=="")tag="div";
            string id=Regex.Match(token,"#[A-Za-z0-9_-]+").Value.TrimStart('#');
            string classes=string.Join(" ",Regex.Matches(token,@"\.[A-Za-z0-9_-]+").Select(x=>x.Value[1..]));
            string target=tag=="a"?" href='"+(part.Contains("#playlist")?"#playlist1":href)+"'":"";
            contents=$"<{tag} id='{id}' class='{classes}'{target}>{contents}</{tag}>";
        }
        return contents;
    }
    int cssCount=0,detailCount=0;
    var sanitized=website.Select(row=>JsonSerializer.Deserialize<JsonElement>(row.Config)).ToArray();
    Check(sanitized.All(x=>AnimekoSelectors.Supported(x)&&x.EnumerateObject().All(p=>p.Name.StartsWith("selector",StringComparison.Ordinal)||
        p.Name is "searchUrl" or "subjectFormatId" or "channelFormatId" or "rawBaseUrl")),
        "白名单清洗后保留解析所需字段，不携带外部访问参数");
    foreach(var entry in approved.Concat(sanitized)){
        string type=entry.GetProperty("subjectFormatId").GetString()!;
        var search=new Uri(entry.GetProperty("searchUrl").GetString()!.Replace("{keyword}","demo"));
        var detail=new Uri(search,"/anime/32/");
        if(type=="json-path-indexed"){
            detail=new Uri(AnimekoSelectors.Search(entry,search,"""{"info":{"rows":[{"vod_name":"星港","vod_id":32}]},"list":[{"name":"星港","id":"32"}]}""").Single().Link);
        }else{
            var item=entry.GetProperty(type=="a"?"selectorSubjectFormatA":"selectorSubjectFormatIndexed");
            string html=Markup(item,type=="a"?"selectLists":"selectNames","星港","/anime/32/");
            if(type=="indexed"&&!html.Contains(" href="))html+=Markup(item,"selectLinks","","/anime/32/");
            if(AnimekoSelectors.Search(entry,search,html) is [{Title:"星港",Link:var link}]&&link==detail.AbsoluteUri)cssCount++;
        }
        var ch=entry.GetProperty("selectorChannelFormatFlattened");
        var caption=Markup(ch,"selectChannelNames","超清蓝光","#playlist1");
        string line=Markup(ch,"selectEpisodesFromList","第8集","/vodplay/32-1-1.html")+
                    Markup(ch,"selectEpisodesFromList","第1话","/vodplay/32-1-2.html")+
                    Markup(ch,"selectEpisodesFromList","SP 9","/vodplay/32-1-3.html");
        if(detail.IdnHost=="dilidili.io")line=line.Replace("/vodplay/32-1-1.html","/watch/32-ep8/")
            .Replace("/vodplay/32-1-2.html","/watch/32-ep1/").Replace("/vodplay/32-1-3.html","/watch/32-ep9/");
        var detailPage=caption+Markup(ch,"selectEpisodeLists",line,"");
        var lines=AnimekoSelectors.Episodes(entry,detail,detailPage);
        if(lines is [{Name:"超清蓝光",Episodes:[1,8]}])detailCount++;
    }
    Check(cssCount==17+sanitized.Count(x=>x.GetProperty("subjectFormatId").GetString()!="json-path-indexed"),
        "17 份 HTTPS 网页及正式清洗版本的标题与详情链接逐一匹配");
    Check(detailCount==22+sanitized.Length,"22 份 HTTPS 配置及正式清洗的 20 个来源逐一解析合成分集页");
}
Console.WriteLine($"Animeko selectors {count} passed");
