using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Xuji.Core;

public sealed partial class Store {
    sealed record ChapterLayout(string Host,string Names,string Lists,string Episodes);
    static readonly Lazy<Dictionary<string,ChapterLayout>> Chapters=new(LoadChapters);
    static Dictionary<string,ChapterLayout> LoadChapters(){
        var layouts=new Dictionary<string,ChapterLayout>();
        var assembly=typeof(Store).Assembly;
        foreach(var path in assembly.GetManifestResourceNames().Where(x=>x.StartsWith("Xuji.Flow.",StringComparison.Ordinal)&&x.EndsWith(".json",StringComparison.Ordinal))){
            using var stream=assembly.GetManifestResourceStream(path)!;
            using var doc=JsonDocument.Parse(stream);
            string Field(string key)=>doc.RootElement.GetProperty(key).GetString()!;
            string name=Field("name");
            if(name is "七色动漫" or "girigiri愛動漫"||doc.RootElement.TryGetProperty("chapterMode",out var mode)&&mode.GetString()=="api")continue;
            layouts.Add(name,new(new Uri(Field("baseUrl")).Host,Field("lineNames"),Field("lineList"),Field("episode")));
        }
        return layouts;
    }
    public static bool SupportsFlowPage(string provider)=>Chapters.Value.ContainsKey(provider);
    static (Uri Url,string Work) FlowDetailUri(SourceCandidate hit){
        if(hit.Source!=FlowId(hit.Provider))throw new InvalidDataException("来源与作品不符。");
        if(hit.Provider=="花子动漫"){
            if(!Regex.IsMatch(hit.Link,@"\A[1-9][0-9]{0,17}\z"))throw new InvalidDataException("花子作品编号无效。");
            return (new Uri("https://www.huazidm.com/api/videos/"+hit.Link),hit.Link);
        }
        if(!Uri.TryCreate(hit.Link,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!uri.IsDefaultPort||
           uri.UserInfo!=""||uri.Fragment!=""||uri.Query!=""||
           (uri.Host!=Chapters.Value[hit.Provider].Host&&!(hit.Provider=="MX动漫"&&uri.Host=="www.880nnn.com"))||
           !Regex.IsMatch(uri.AbsolutePath,@"\A/[a-zA-Z0-9_./-]{1,200}\z")||
           hit.Provider==AnimeFlowProfiles.NeoSekai&&!Regex.IsMatch(uri.AbsolutePath,@"\A/anime/[A-Za-z0-9_-]{1,128}\z")||
           hit.Provider=="AGE动漫"&&!Regex.IsMatch(uri.AbsolutePath,@"\A/(detail/[0-9]+|voddetail/[0-9]+\.html)\z"))
            throw new InvalidDataException("作品地址不在内置站点范围内。");
        return (uri,uri.AbsolutePath);
    }
    static string DirectLabel(XElement node)=>string.Concat(node.Nodes().OfType<XText>().Select(t=>t.Value)).Trim();

    // Work cards can include a title, an episode badge and a duration. Prefer
    // explicit episode labels; never use the tab order or the URL slot as a
    // substitute for an episode number when the upstream list is reversed.
    static int CardEpisode(XElement a){
        var labels=new[]{DirectLabel(a),a.Value,(string?)a.Attribute("title")??"",(string?)a.Attribute("aria-label")??""}
            .Concat(a.Elements().Select(x=>x.Value));
        var numbers=new HashSet<int>();
        foreach(var text in labels){
            if(text.Length>512)continue;
            var value=text.Trim().Normalize(NormalizationForm.FormKC);
            int n=FlowDetails.Number(value);
            if(n==0){
                var m=Regex.Match(value,@"\A(?:第\s*(\d{1,5})\s*[集话話]|(?:EP(?:ISODE)?\.?\s*|#)(\d{1,5}))(?:\z|[\s:：·-])",
                    RegexOptions.NonBacktracking|RegexOptions.IgnoreCase);
                if(m.Success)int.TryParse(m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value,out n);
            }
            if(n>0)numbers.Add(n);
        }
        if(numbers.Count>1)throw new InvalidDataException("同一分集链接有冲突的集号。");
        return numbers.SingleOrDefault();
    }
    static Uri CardPage(SourceCandidate hit,Uri detail,string? href){
        if(string.IsNullOrWhiteSpace(href)||href.Contains('\\')||href.Any(char.IsControl)||
           !Uri.TryCreate(detail,href,out var page)||page.Scheme!="https"||page.Host!=detail.Host||!page.IsDefaultPort||
           page.UserInfo!=""||page.Query!=""||page.Fragment!=""||page==detail||
           !Regex.IsMatch(page.AbsolutePath,@"\A/[a-zA-Z0-9_./-]{1,240}\z"))
            throw new InvalidDataException("分集未提供有效的同站播放页。");
        if(hit.Provider==AnimeFlowProfiles.NeoSekai&&page.AbsolutePath.StartsWith("/anime/",StringComparison.Ordinal)&&
           !page.AbsolutePath.StartsWith(detail.AbsolutePath+"/",StringComparison.Ordinal))
            throw new InvalidDataException("播放页作品编号与所选作品不符。");
        if(hit.Provider==AnimeFlowProfiles.Dmxq&&Regex.Match(detail.AbsolutePath,@"\A/voddetail/([\w-]+)\.html\z") is {Success:true} work&&
           page.AbsolutePath.StartsWith("/vodplay/",StringComparison.Ordinal)&&
           Regex.Match(page.AbsolutePath,@"\A/vodplay/([\w-]+)-\d+-\d+\.html\z").Groups[1].Value!=work.Groups[1].Value)
            throw new InvalidDataException("播放页作品编号与所选作品不符。");
        return page;
    }
    internal static EpisodeLine[] FlowChapters(SourceCandidate hit,string body,Dictionary<(string,int),string>? links=null){
        if(hit.Provider=="花子动漫"){
            try{
                using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});
                var data=doc.RootElement.GetProperty("data");
                if(data.GetProperty("vodId").ToString()!=hit.Link||data.GetProperty("vodName").GetString()!=hit.Title)
                    throw new InvalidDataException("花子作品编号或标题不符。");
                return data.GetProperty("playSources").EnumerateArray().Take(129).Select((s,i)=>{
                    var line=FlowDetails.Line(s.GetProperty("sourceName").GetString()??"",
                        s.GetProperty("episodes").EnumerateArray().Select(e=>e.GetProperty("name").GetString()??""));
                    foreach(var n in line.Episodes)links?.Add((line.Name,n),$"/#/anime/{hit.Link}?from={i}&ep={n}");
                    return line;
                }).ToArray();
            }catch(Exception ex)when(ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException){
                throw new InvalidDataException("花子分集详情格式异常。");
            }
        }
        var cardDetail=hit.Provider is AnimeFlowProfiles.NeoSekai or AnimeFlowProfiles.Dmxq?FlowDetailUri(hit).Url:null;
        var tree=AnimeFlowProfiles.HtmlTree(body,keepPageTitle:true);
        var expected=hit.Title.Normalize(NormalizationForm.FormKC);
        var title=tree.Descendants("title").FirstOrDefault()?.Value.Trim().Normalize(NormalizationForm.FormKC)??"";
        if(Regex.IsMatch(title,"验证码|人机验证|身份验证|访问受限|Just a moment|Access Denied",RegexOptions.IgnoreCase)||
           !(tree.Descendants("h1").Any(h=>h.Value.Trim().Normalize(NormalizationForm.FormKC)==expected)||
             title==expected||title.StartsWith("《"+expected+"》",StringComparison.Ordinal)||
             new[]{" - "," | ","_","-"," 在线观看"}.Any(sep=>title.StartsWith(expected+sep,StringComparison.Ordinal))))
            throw new InvalidDataException("详情标题与所选作品不符或站点要求验证。");
        var rule=Chapters.Value[hit.Provider];
        var names=tree.XPathSelectElements("."+rule.Names).Take(129).ToArray();
        var lists=tree.XPathSelectElements("."+rule.Lists).Take(129).ToArray();
        if(names.Length==0&&lists.Length==0)throw new InvalidDataException("作品详情未列出播放线路，无法确认有可播放分集。");
        if(names.Length is 0 or >128||names.Length!=lists.Length)throw new InvalidDataException("线路名称与分组数量不符。");
        var available=new List<EpisodeLine>();
        for(int i=0;i<lists.Length;i++){
            var group=lists[i];
            var name=names[i];
            if(hit.Provider=="akianime")name.Descendants("span").Where(n=>(string?)n.Attribute("class")=="badge").Remove();
            var entries=group.XPathSelectElements("."+rule.Episodes).Take(100001).ToArray();
            var label=hit.Provider is "动漫KIKU" or "月之祠"?(string?)name.Attribute("alt")??name.Value:name.Value;
            if(cardDetail!=null&&DirectLabel(name) is {Length:>0} direct)label=direct;
            // Keep the original name/group pairing. The server's line id is in each
            // play URL and can differ from both the label and the tab position.
            if(PlaybackLineBlocklist.FilterGroup(hit,label,entries.Select(a=>(string?)a.Attribute("href"))))continue;
            if(cardDetail!=null){
                var numbered=entries.Select(a=>(Anchor:a,Episode:CardEpisode(a))).Where(x=>x.Episode>0).ToArray();
                var cardLine=FlowDetails.Line(label,numbered.Select(x=>x.Episode.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                var pages=new HashSet<Uri>();
                foreach(var (anchor,episode) in numbered){
                    var page=CardPage(hit,cardDetail,(string?)anchor.Attribute("href"));
                    if(!pages.Add(page)||links!=null&&!links.TryAdd((cardLine.Name,episode),page.AbsoluteUri))
                        throw new InvalidDataException("同一线路的分集地址重复。");
                }
                available.Add(cardLine);
                continue;
            }
            var line=FlowDetails.Line(label,entries.Select(a=>a.Value));
            if(links!=null)foreach(var a in entries){
                int n=FlowDetails.Number(a.Value);
                if(n>0&&a.Attribute("href") is {} href&&!links.TryAdd((line.Name,n),href.Value))
                    throw new InvalidDataException("线路集号重复。");
            }
            available.Add(line);
        }
        if(available.Count==0)throw new InvalidDataException(PlaybackLineBlocklist.Rejected);
        return available.ToArray();
    }
    internal static Uri ResolveFlowPage(SourceCandidate hit,string html,SourceRoute route){
        PlaybackLineBlocklist.Check(hit.Source,route.Line);
        var (detail,_)=PublicDetail(hit);
        var links=new Dictionary<(string,int),string>();
        var pack=ReadPublicEpisodes(hit,html);
        FlowChapters(hit,html,links);
        var n=route.Original>0?route.Original:route.Episode;
        if(route.Source!=hit.Source||!pack.Lines.Any(l=>l.Name==route.Line&&l.Episodes.Contains(n))||
           !links.TryGetValue((route.Line,n),out var href)||!Uri.TryCreate(detail,href,out var page)||
           page.Scheme!="https"||page.Host!=detail.Host||!page.IsDefaultPort||page.UserInfo!=""||
           hit.Provider!="花子动漫"&&(!Regex.IsMatch(page.AbsolutePath,@"\A/[a-zA-Z0-9_./-]{1,240}\z")||
               page.Query!=""||page.Fragment!=""||page==detail))
            throw new InvalidDataException("未找到所选线路及集号对应的同站播放页。");
        // Keep the site's own line/slot identifiers. Only the work id must match.
        var paths=hit.Provider switch{
            "AGE动漫"=>(@"^/(?:detail|voddetail)/(\d+)",@"^/play/(\d+)/\d+/\d+$"),
            "MX动漫"=>(@"^/detail/(\d+)/?$",@"^/play/(\d+)-\d+-\d+/?$"),
            "akianime"=>(@"^/bgmdetail/(\w+)\.html$",@"^/bgmplay/(\w+)-\d+-\d+\.html$"),
            "动漫巴士"=>(@"^/v/(\d+)\.html$",@"^/p/(\d+)-\d+-\d+\.html$"),
            "月之祠"=>(@"^/anime/(\d+)\.html$",@"^/anime/(\d+)/play/\d+-\d+\.html$"),
            "Fantuan"=>(@"^/anime/(\d+)$",@"^/anime/(\d+)/play/\d+/\d+$"),
            _ when detail.Host is "dmghg1.com" or "www.dmmiku.com"=>(@"^/index\.php/vod/detail/id/(\d+)\.html$",@"^/index\.php/vod/play/id/(\d+)/sid/\d+/nid/\d+\.html$"),
            _=>("","")
        };
        if(paths.Item1!=""){
            var work=Regex.Match(detail.AbsolutePath,paths.Item1);
            if(!work.Success||work.Groups[1].Value!=Regex.Match(page.AbsolutePath,paths.Item2).Groups[1].Value)
                throw new InvalidDataException("播放页作品编号与所选作品不符。");
        }
        PlaybackLineBlocklist.Check(page);
        return page;
    }
}
