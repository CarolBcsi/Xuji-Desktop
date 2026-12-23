using Xuji.Core;
using Rule=Xuji.Core.AnimeFlowProfiles;
using Policy=Xuji.Core.PlaybackLineBlocklist;

RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-FlowXPath-").FullName;
int checks=0;
void Check(bool expected,string name){
    if(!expected)throw new Exception(name);
    Console.WriteLine($"PASS {++checks} {name}");
}
void Reject(Action step,string name){
    try{step();}
    catch(InvalidDataException){Check(true,name);return;}
    throw new Exception(name);
}
string Raw(string file){
    if(args.Length==1)return File.ReadAllText(Path.Combine(args[0],file+".json"));
    using var stream=typeof(Store).Assembly.GetManifestResourceStream("Xuji.Flow."+file+".json")??throw new Exception("缺少嵌入上游规则");
    using var reader=new StreamReader(stream);
    return reader.ReadToEnd();
}
var dm=Rule.Parse(Raw("dmxq")).Single();
Check(dm.Name==Rule.Dmxq&&Rule.SearchUrl(dm,"星港 &").StartsWith("https://www.dmxq30.com/vodsearch/-------------.html?wd=%E6%98%9F%E6%B8%AF%20%26"),"大米星球真实规则和关键词编码");
var neo=Rule.Parse(Raw("neosek")).Single();
Check(neo.Name==Rule.NeoSekai&&neo.IsApi&&neo.ChapterUrl==""&&Rule.SearchUrl(neo,"星港").Contains("%E6%98%9F%E6%B8%AF"),"NeoSekai API 搜索、HTML 分集");
var card="""<div><div class="module-card-item-info"><div class="module-card-item-title"><a href="/voddetail/4321.html"><em>星</em>港</a></div></div></div>""";
var cards="""<main id="main-content"><aside><div class="module-items module-card-items">"""+card+card.Replace("/voddetail/","https://elsewhere.example.org/")+card.Replace("/voddetail/","//www.dmxq30.com:8012/")+"</div></aside></main>";
var dmResult=Rule.ReadResults(dm,cards).Single();
Check(dmResult==new AnimeSearchHit("星港","https://www.dmxq30.com/voddetail/4321.html"),"仅匹配指定 ID 下同站作品");
var response="""{"data":{"items":[{"id":42,"title":"星港"},{"id":"abc-12","title":"新作"},{"id":"../x","title":"非法"},{"id":"https://example.org/","title":"非法"}]}}""";
var rows=Rule.ReadResults(neo,response);
Check(rows.Length==2&&rows[0].Link=="https://neosek.ai/anime/42"&&rows[1].Link=="https://neosek.ai/anime/abc-12","模板保留合法编号，拒绝外域和路径穿越");
Reject(()=>Rule.Parse(Raw("dmxq").Replace("*[@id='main-content']","*")),"拒绝无约束通配");
Reject(()=>Rule.Parse(Raw("dmxq").Replace("www.dmxq30.com","elsewhere.example.org")),"大米星球错误域名");
Reject(()=>Rule.Parse(Raw("neosek").Replace("neosek.ai/anime/","elsewhere.example.org/anime/")),"NeoSekai 错误作品域名");
if(args.Length==1)return;
using var db=new Store(RuntimePaths.Database);
db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
SourceCandidate Hit(AnimeProfile profile,AnimeSearchHit found)=>new("Test",1,Store.FlowId(profile.Name),profile.Name,found.Title,found.Link,"精确",true);
SourceRoute Route(SourceCandidate hit,string label,int number)=>new(hit.Show,1,number,hit.Source,hit.Provider,hit.Title,"",0,false){Line=label,Original=number};
var d=Hit(dm,dmResult);
var n=Hit(neo,rows[0]);
foreach(var hit in new[]{d,n}){
    var provider=db.SourceProviders().Single(x=>x.Id==hit.Source);
    Check(provider.Profile==Rule.OfflineLayout(hit.Provider)&&provider.Profile!=null&&Store.SupportsPlayPage(hit.Source)&&
          Store.SupportsPublicEpisodes(hit.Provider)&&Store.PublicDetail(hit).Url.AbsoluteUri==hit.Link,hit.Provider+" 已接入目录、详情和播放");
    Reject(()=>Store.PublicDetail(hit with{Link="https://wrong.example.org/voddetail/42.html"}),hit.Provider+" 拒绝跨域详情");
}
const string dHtml="""
    <h1>星港</h1>
    <nav id="y-playList"><div><span>高清<i>2</i></span></div><div><span>备用<b>1</b></span></div></nav>
    <section id="panel1">
      <div class="module-play-list"><div>
        <a href="/vodplay/4321-5-1.html">第03话</a>
        <a href="/vodplay/4321-5-9.html">第01话</a>
      </div></div>
      <div class="module-play-list"><div><a href="/vodplay/4321-9-7.html">第1话</a></div></div>
    </section>
    """;
var adPack=Store.ReadPublicEpisodes(d,dHtml.Replace("高清","极速蓝光- S")
    .Replace("4321-5-","4321-16-"));
Check(adPack.Lines.Length==1&&adPack.Lines[0].Name=="备用"&&
    PlaybackLineBlocklist.Listed(new Uri("https://www.dmxq30.com/vodplay/4321-16-1.html"))&&
    !PlaybackLineBlocklist.Listed(new Uri("https://www.dmxq30.com/vodplay/4321-9-7.html")),"大米画面博彩叠字，按实际线路名及链接屏蔽");
const string nHtml="""
    <html><head><title>星港 - NeoSekai</title></head><body>
    <h2 id="work-episodes">全集 <small>3</small></h2>
    <section aria-labelledby="work-episodes"><div><ol>
        <li><a href="/anime/42/watch/789"><span>第3話</span><b>归途</b><i>23:10</i></a></li>
        <li><a href="/watch/299" aria-label="Episode 2: 故事">播放</a></li>
        <li><a href="/watch/001">第1集 相遇</a></li>
        <li><a href="/other">特典</a></li>
    </ol></div></section></body></html>
    """;
var dLine=Store.ReadPublicEpisodes(d,dHtml).Lines;
Check(dLine.Length==2&&dLine[0].Name=="高清"&&dLine[0].Episodes.SequenceEqual([1,3]),"大米直接线路名忽略徽标，倒序缺集不补号");
Check(Store.ResolveFlowPage(d,dHtml,Route(d,"高清",1)).AbsolutePath=="/vodplay/4321-5-9.html","大米保留线路和页面位置");
var nLine=Store.ReadPublicEpisodes(n,nHtml).Lines.Single();
Check(nLine.Name=="全集"&&nLine.Episodes.SequenceEqual([1,2,3]),"NeoSekai 分集卡片、辅助文字和特典分离");
Check(Store.ResolveFlowPage(n,nHtml,Route(n,"全集",7) with{Original=2}).AbsoluteUri=="https://neosek.ai/watch/299","NeoSekai 映射偏移还原原集号");
Reject(()=>Store.ResolveFlowPage(d,dHtml,Route(d,"高清",2)),"缺失集号不得推算页码");
Reject(()=>Store.ReadPublicEpisodes(d,dHtml.Replace("4321-5-1","9999-5-1")),"大米跨作品");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml.Replace("/anime/42/","/anime/421/")),"NeoSekai 跨作品");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml.Replace("/watch/299","https://wrong.example.org/a")),"外域播放页");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml.Replace("/watch/299","/watch/001")),"重复地址不能冒充多集");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml.Replace("播放</a>","第7集</a>")),"冲突标签需复核");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml.Replace("星港","其他番")),"错标题不绑定");
var entry=new BangumiEntry(123456,"星港","星港",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
foreach(var (hit,profile,search,html) in new[]{(d,dm,cards,dHtml),(n,neo,response,nHtml)}){
    db.EnableSource(hit.Source,true);
    db.PinSource(show,1,hit.Source);
    var source=new Fixture(Rule.SearchUrl(profile,"星港"),search,profile.IsApi?"application/json":"text/html");
    var result=(await db.SearchOnlineCoreAsync(show,1,source,onlySource:hit.Source)).Single();
    Check(result.ExactLink==hit.Link&&source.Calls==1,hit.Provider+" 联搜唯一匹配 · "+result.Status);
    var row=db.SourceCandidates(show,1).Single(x=>x.Source==hit.Source&&x.Verdict=="精确");
    db.BindSource(row,true);
    row=row with{Bound=true};
    var page=new Fixture(hit.Link,html,"text/html");
    await db.RefreshOnlineEpisodesCoreAsync(row,true,page);
    var route=db.SourceRoutes(show,1).Single(x=>x.Source==hit.Source&&x.Episode==1);
    Check(page.Calls==1&&!db.SourceDownloadAllowed(hit.Source),hit.Provider+" HTML 分集入库不开放下载");
    var play=await db.ResolvePlayPageAsync(route,default,(u,_)=>u.AbsoluteUri==hit.Link?Task.FromResult(html):throw new Exception("意外请求"));
    Check(play.AbsolutePath==(profile==dm?"/vodplay/4321-5-9.html":"/watch/001"),hit.Provider+" 从已绑定集号定位实际页面");
}
var initial=Policy.Read();
Policy.Save(initial,[..initial,new(d.Source,"高清","隔离回归"),new(n.Source,"全集","隔离回归")]);
Check(Store.ReadPublicEpisodes(d,dHtml).Lines.Single().Name=="备用"&&Store.ResolveFlowPage(d,dHtml,Route(d,"备用",1)).AbsolutePath=="/vodplay/4321-9-7.html",
    "黑名单不改变保留线路的原始位置");
Reject(()=>Store.ResolveFlowPage(d,dHtml,Route(d,"高清",1)),"禁用旧映射无法定位播放页");
Reject(()=>Store.ReadPublicEpisodes(n,nHtml),"唯一线路禁用后无自动候选");
Console.WriteLine($"PASS {checks} 项，真实规则，离线合成响应，未访问站点或媒体。");

sealed class Fixture(string address,string body,string mime):HttpMessageHandler{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(++Calls!=1||request.RequestUri?.AbsoluteUri!=address||request.Method!=HttpMethod.Get)
            throw new Exception("非预期请求");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){
            Content=new StringContent(body,System.Text.Encoding.UTF8,mime),RequestMessage=request});
    }
}
