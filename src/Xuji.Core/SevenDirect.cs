using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Xuji.Core;

// An explicitly requested, ephemeral observation. Not a download grant or receipt.
public sealed record SevenDirect(int Episode,int Line,int Slot,string Mp4);

public sealed partial class Store {
    const string SevenHost="www.7sefun.top";

    public Task<SevenDirect> ResolveSevenDirectAsync(SourceRoute route,bool authorized,CancellationToken token=default)=>
        ResolveSevenDirectCore(route,authorized,PublicCatalogTransport(),token);

    internal async Task<SevenDirect> ResolveSevenDirectCore(SourceRoute route,bool authorized,
        HttpMessageHandler transport,CancellationToken token=default){
        using var client=new HttpClient(transport){Timeout=Timeout.InfiniteTimeSpan};
        token.ThrowIfCancellationRequested();
        if(!authorized)throw new InvalidOperationException("请先确认获准核对所选正片的公开直链。");
        var match=Regex.Match(route.Line,@"\A七色线路 ([1-9][0-9]{0,4})\z",RegexOptions.NonBacktracking);
        if(route.Source!=FlowId("七色动漫")||route.Provider!="七色动漫"||!match.Success||route.Attachment||
           route.Episode is <1 or >99999||route.Episode!=route.Original)
            throw new InvalidOperationException("请选择单集七色动漫的原集号公开线路，不接受偏移、附件或其他来源。");
        int line=int.Parse(match.Groups[1].Value);
        var control=Control();
        var epoch=SourcePolicyEpoch();
        var show=route.Show;
        int season=route.Season;
        ShelfStopped();
        var hit=AutoBindingChoice(show,season,route.Source);
        var (detail,work)=PublicDetail(hit);
        if(detail.IdnHost!=SevenHost||BangumiFor(show) is not {} subject||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)
            throw new InvalidOperationException("未识别七色原站详情或 Bangumi 关联。");
        void Guard(){
            token.ThrowIfCancellationRequested();
            ReadHome(()=>{
                var row=ShelfShow(show,season);
                if(Control()!=control||SourcePolicyEpoch()!=epoch||!WatchAllowed(row,subject,season)||!row.Download||
                   WatchSeason(row,entry)!=season||IsReviewBlocked(show,season,route.Episode)||
                   AutoBindingChoice(show,season,route.Source)!=hit||!SourceRoutes(show,season).Contains(route)||
                   CurrentEdition(show,season).Active||AutoFeeds(show).Any(x=>x.Source==route.Source&&x.Season==season)||
                   OnlineWatchHolds().Contains(SevenHost,StringComparer.OrdinalIgnoreCase)||
                   FeedPauses().Any(p=>p.Host.Equals(SevenHost,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("请核对追踪与下载权限、季号、首选线路、版本限制、订阅及站点暂停状态。");
            });
        }
        Guard();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(24));
        try{
            string body=await ReadLookupAsync(client,detail,false,limit.Token).ConfigureAwait(false);
            Guard();
            RejectVerificationPage(body);
            var slots=new Dictionary<(int Line,int Episode),int>();
            _=ReadPublicEpisodes(hit,body,slots);
            if(!slots.TryGetValue((line,route.Episode),out int slot))
                throw new InvalidDataException("七色作品页没有该线路和可见集号，未推算播放地址。");
            // The detail parser only admits exact same-work /vodplay/{work}-{line}-{slot}.html links.
            var play=new Uri(detail,$"/vodplay/{work}-{line}-{slot}.html");
            Guard();
            var html=await ReadLookupAsync(client,play,false,limit.Token).ConfigureAwait(false);
            var url=SevenPublicMp4(html,play,hit.Title,route.Episode);
            Guard();
            return new(route.Episode,line,slot,url);
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("七色页面读取超时，未重试。");
        }
    }

    internal static string SevenPublicMp4(string html,Uri page,string title,int episode){
        if(string.IsNullOrWhiteSpace(html)||Encoding.UTF8.GetByteCount(html)>4*1024*1024||
           page.Scheme!=Uri.UriSchemeHttps||!page.IsDefaultPort||page.IdnHost!=SevenHost||
           !DetailChapter.IsMatch(page.AbsolutePath)||title.Length is 0 or >512)
            throw new InvalidDataException("无效的七色播放页。");
        RejectVerificationPage(html);
        // Normalize the HTML boolean download attribute, never text inside quoted values.
        html=Regex.Replace(html,"""(<a\b(?:[^'"<>]|'[^']*'|"[^"]*")*?)\sdownload(?=[\s/>])(?!\s*=)""",
            "$1 download=\"\"",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(300));
        var tree=AnimeFlowProfiles.HtmlTree(html,keepPageTitle:true);
        static string Attr(XElement n,string name)=>(string?)n.Attribute(name)??"";
        if(tree.Descendants("base").Any()||tree.Descendants("meta").Any(m=>Attr(m,"http-equiv").Trim().Equals("refresh",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("七色页面包含基础地址或跳转，未跟随。");
        var canon=tree.Descendants("link").Where(n=>Attr(n,"rel").Trim().Equals("canonical",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(canon.Length>1||canon.Length==1&&(!Uri.TryCreate(page,Attr(canon[0],"href"),out var actual)||actual.AbsoluteUri!=page.AbsoluteUri))
            throw new InvalidDataException("七色播放页与所选作品、线路或位置冲突。");
        static bool Visible(XElement node)=>!node.AncestorsAndSelf().Any(n=>n.Name.LocalName is
            "template" or "noscript" or "iframe" or "svg" or "object" or "embed" or "textarea" or "picture"||
            n.Attribute("hidden")!=null||Attr(n,"aria-hidden")=="true");
        var headings=tree.Descendants().Where(n=>n.Name.LocalName is "title" or "h1"&&Visible(n)).ToArray();
        if(headings.GroupBy(n=>n.Name).Any(g=>g.Count()>1))throw new InvalidDataException("播放页含多个冲突标题。");
        string expected=title.Normalize(NormalizationForm.FormKC);
        bool labelSeen=false,playbackTitle=false;
        foreach(var node in headings){
            string text=node.Value.Normalize(NormalizationForm.FormKC).Trim();
            if(text.Length>1024||Regex.IsMatch(text,@"预告|預告|花絮|特典|番外|先导片|片段|(?:^|\W)(?:PV|OP|ED|OVA|OAD|SP)(?:\W|$)",RegexOptions.IgnoreCase))
                throw new InvalidDataException("七色播放页标题异常或不是正片。");
            text=Regex.Replace(text,@"\s*[-_｜|]\s*七色番动漫视频网.*\z","").Trim();
            if(node.Name.LocalName=="title"&&text=="在线播放"+expected){
                playbackTitle=true;
                continue;
            }
            var labels=Regex.Matches(text,@"第\s*([0-9]{1,5})\s*[集话話]",RegexOptions.NonBacktracking);
            if(labels.Count>1||labels.Count==1&&int.Parse(labels[0].Groups[1].Value)!=episode)
                throw new InvalidDataException("七色播放页集号不符。");
            if(labels.Count==1){
                labelSeen=true;
                text=text.Replace(labels[0].Value,"").Trim(' ','-','_','·');
            }
            if(text!=expected&&text!="《"+expected+"》")
                throw new InvalidDataException("七色播放页作品标题不符。");
        }
        if(playbackTitle){
            // The live template has no episode in <title>. Only an exact link back
            // to this work, line and slot may supply the episode, not the slot number.
            var links=tree.Descendants("a").Where(Visible).Where(a=>Attr(a,"href")==page.AbsolutePath).ToArray();
            if(links.Length!=1||links[0].Value.Trim()!=$"第{episode}集"||Attr(links[0],"title")!=$"第{episode}集")
                throw new InvalidDataException("七色播放页未确认当前线路和集号。");
            labelSeen=true;
        }
        if(!labelSeen)throw new InvalidDataException("七色播放页未标明正片标题与集号。");
        var urls=new HashSet<string>(StringComparer.Ordinal);
        foreach(var node in tree.Descendants().Where(Visible)){
            string path=node.Name.LocalName switch{
                "video"=>Attr(node,"src"),
                "source" when node.Parent?.Name=="video"=>Attr(node,"src"),
                "a" when node.Attribute("download")!=null=>Attr(node,"href"),
                _=>""
            };
            if(path=="")continue;
            if(path.StartsWith("//",StringComparison.Ordinal)||path.IndexOfAny(['?','#','@','\\'])>=0||
               path.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||path.Split('/').Any(x=>x is "." or "..")||
               path.Contains("%2e",StringComparison.OrdinalIgnoreCase)||!Uri.TryCreate(page,path,out var url)||
               url.IdnHost!=SevenHost||!FeedMonitor.IsDirectMp4(url.AbsoluteUri))
                throw new InvalidDataException("七色播放页含异站、带参或非公开 MP4 链接，未采用。");
            urls.Add(url.AbsoluteUri);
        }
        if(urls.Count==0)throw new InvalidDataException("七色播放页未公开同站 MP4，不解析脚本、嵌入播放器或播放列表。");
        if(urls.Count>1)throw new InvalidDataException("七色播放页有多个正片地址，未自动选择。");
        return urls.Single();
    }
}
