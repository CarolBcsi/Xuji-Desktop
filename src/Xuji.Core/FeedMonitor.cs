using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Xuji.Core;

public sealed record FeedEntry(string Source,string Show,int Season,int Episode,string Title,string Mp4,DateTimeOffset FirstSeen){
    public string LocalTime=>FirstSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Media=>Mp4==""?"仅观察":new Uri(Mp4).Host+" · MP4";
}
public sealed record FeedReport(string Status,string Reason,string Title,int Added,FeedEntry[] Entries){
    internal int? ProgrammeTotal {get;init;}
    internal bool? ProgrammeComplete {get;init;}
}

public static class FeedMonitor {
    const int Limit=4*1024*1024;
    const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.Singleline;
    static readonly TimeSpan Timeout=TimeSpan.FromMilliseconds(500);
    static Match Match(string s,string pattern)=>Regex.Match(s,pattern,Options,Timeout);
    static bool Has(string s,string pattern)=>Regex.IsMatch(s,pattern,Options,Timeout);
    static string Replace(string s,string pattern)=>Regex.Replace(s,pattern," ",Options,Timeout);
    static string Text(string html)=>Replace(WebUtility.HtmlDecode(Replace(html,@"<[^>]*>")),@"\s+").Trim();
    static FeedReport Stop(string why,string state="invalid")=>new(state,why,"",0,[]);
    static int Number(string label){
        if(int.TryParse(label,NumberStyles.None,CultureInfo.InvariantCulture,out var n))return n;
        if(!Has(label,@"\A(?:[一二三四五六七八九]百零?)?(?:[一二三四五六七八九]?十)?[一二三四五六七八九]?\z"))return 0;
        int total=0,digit=0;
        foreach(var c in label){
            if(c is '十' or '百'){total+=(digit==0?1:digit)*(c=='十'?10:100);digit=0;}
            else digit="零一二三四五六七八九".IndexOf(c);
        }
        return total+digit;
    }
    static bool Special(string label)=>Has(label,@"预告|花絮|特典|番外|(?:^|[^a-z])(?:PV|OP|ED|OVA|OAD|SP)(?:[^a-z]|$)");
    static bool CorrectSeason(string label,int season){
        foreach(Match m in Regex.Matches(label.Normalize(NormalizationForm.FormKC),@"第\s*(?<n>[0-9零一二三四五六七八九十百]+)\s*季|(?:^|[^A-Za-z])S(?<n>\d+)\s*E\d+",Options,Timeout))
            if(Number(m.Groups["n"].Value)!=season)return false;
        return true;
    }
    static int Episode(string label,bool feed=false){
        var s=label.Normalize(NormalizationForm.FormKC);
        if(Special(s))return 0;
        var pattern=@"第\s*(?<n>[0-9零一二三四五六七八九十百]+)\s*[集话話]";
        if(feed)pattern+=@"|(?:^|[^a-z])(?:S\d+\s*E|Episode|EP)\s*(?<n>\d+)(?![\d.])";
        var hits=Regex.Matches(s,pattern,Options,Timeout).Select(m=>Number(m.Groups["n"].Value)).Distinct().ToArray();
        if(hits.Length==0&&Has(s,@"\A[0-9]{1,3}\z"))return Number(s);
        return hits.Length==1&&hits[0] is >0 and <=99999?hits[0]:0;
    }
    public static bool IsDirectMp4(string url){
        if(string.IsNullOrWhiteSpace(url)||url.Length>2048||url.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||
           url.IndexOfAny(['?','#','\\','@'])>=0||!url.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||
           !Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||
           uri.HostNameType!=UriHostNameType.Dns||uri.IsLoopback||!uri.Host.Contains('.')||
           uri.Host.EndsWith('.')||uri.Host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase)||
           uri.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase)||uri.UserInfo!="")return false;
        return uri.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)&&
               !Has(uri.AbsolutePath,@"%(?:0[0-9a-f]|1[0-9a-f]|2f|5c|3f|23|25)");
    }

    public static FeedReport Parse(string source,string show,int season,string content,bool authorized=false,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(!Has(source??"",@"\A[a-z0-9_-]{1,64}\z")||!Has(show??"",@"\A[a-z0-9]{1,64}\z")||season is <1 or >9999)
            return Stop("来源标识、番剧 ID 或季号无效。");
        if(string.IsNullOrWhiteSpace(content)||content.Length>Limit)return Stop("内容为空或过大，请核对完整快照。");
        try{
            var stamp=DateTimeOffset.UtcNow;
            FeedEntry Entry(int episode,string title,string url)=>new(source!,show!,season,episode,title,url,stamp);
            var data=content.TrimStart('\uFEFF',' ','\r','\n','\t');
            if(Has(data,@"\A<\?xml\b|<(?:[\w-]+:)?(?:rss|feed)\b|<!DOCTYPE\s+(?:rss|feed)\b"))
                return ParseXml(data,season,authorized,Entry,token);
            return ParseHtml(data,show!,season,Entry,token);
        }catch(XmlException){return Stop("订阅 XML 不完整或含禁止的 DTD / 外部引用。");}
        catch(RegexMatchTimeoutException){return Stop("快照结构过于复杂，未确认集号。");}
        catch(ArgumentException){return Stop("快照文本或编码无效。");}
    }
    static FeedReport ParseHtml(string html,string show,int season,Func<int,string,string,FeedEntry> entry,CancellationToken token){
        var visible=Replace(html,@"<!--.*?-->|<(script|style|template|noscript)\b[^>]*>.*?</\1\s*>");
        var text=Text(visible);
        if(Has(text,@"验证码|人机验证|安全验证|captcha|verify you are human"))return Stop("页面要求验证，请人工处理。","blocked");
        if(Has(text,@"请求过于频繁|访问频繁|限流|访问过于频繁|too many requests|rate limit|(?:^|HTTP\s*)(429|456)\b"))
            return Stop("站点限流，停止读取；请稍后人工核对。","blocked");
        if(Has(text,@"请先登录|需要登录|登录后(?:可|才)|登录失效|sign in to continue|login required|^登录$")||
            Has(visible,@"<input\b[^>]*\btype\s*=\s*['""]?password\b"))return Stop("页面要求登录，未读取账号。","blocked");
        if(Has(text,@"禁止访问|访问被拒绝|access denied|forbidden|^(?:401|403)\b"))return Stop("站点拒绝访问。","blocked");
        if(Has(text,@"页面不存在|页面未找到|page not found|^404\b")||Has(visible,@"<html\b")&&!Has(visible,@"</html\s*>"))
            return Stop("详情页缺失或被截断。");
        var header=Match(visible,@"<h1\b[^>]*>(.*?)</h1\s*>");
        var title=Text(header.Groups[1].Value);
        if(title.Length is 0 or >240||!CorrectSeason(title,season))return Stop("缺少可靠的番名，或详情页季号不一致。");
        var seen=new Dictionary<string,int>();var episodes=new SortedSet<int>();
        foreach(Match a in Regex.Matches(visible,@"<a\b([^>]*)>(.*?)</a\s*>",Options,Timeout)){
            token.ThrowIfCancellationRequested();
            var attrs=a.Groups[1].Value;
            if(Has(attrs,@"(?:^|\s)hidden\b|aria-hidden\s*=\s*['""]?true|display\s*:\s*none"))continue;
            string Attr(string key){
                var m=Match(attrs,@"(?:^|\s)"+key+"""\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""");
                return WebUtility.HtmlDecode(m.Groups[1].Value+m.Groups[2].Value+m.Groups[3].Value);
            }
            var p=Match(Attr("href"),@"\A/vodplay/([a-z0-9]+)-([0-9]+)-([0-9]+)\.html(?:[?#].*)?\z");
            if(!p.Success||p.Groups[1].Value!=show)continue;
            var label=Text(a.Groups[2].Value);
            if(label=="")label=Attr("title");
            var n=Episode(label);
            if(n==0)continue;
            var key=p.Groups[2].Value+"-"+p.Groups[3].Value;
            if(seen.TryGetValue(key,out var old)&&old!=n)return Stop("同一播放条目标注了多个集号，需人工核对。");
            seen[key]=n;episodes.Add(n);
        }
        if(episodes.Count==0)return Stop("未找到该 ID 的可见正片集号，请核对番剧 ID、页面结构或缺页。");
        var partial=Has(visible,@"\brel\s*=\s*['""]?next\b|>\s*下一页\s*<");
        return new(partial?"partial":"ok",partial?"存在后续页，仅记录可见集号，不能推断缺集。":"仅记录详情页显式正片集号，不推断缺集或下载地址。",
            title,0,episodes.Select(n=>entry(n,title,"")).ToArray());
    }

    static FeedReport ParseXml(string data,int season,bool authorized,Func<int,string,string,FeedEntry> entry,CancellationToken token){
        using var reader=XmlReader.Create(new StringReader(data),new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=Limit,MaxCharactersFromEntities=1024,
            IgnoreComments=true,IgnoreProcessingInstructions=true
        });
        var root=XElement.Load(reader);
        XNamespace atom="http://www.w3.org/2005/Atom";
        XNamespace itunes="http://www.itunes.com/dtds/podcast-1.0.dtd";
        bool rss=root.Name=="rss";
        if(!rss&&root.Name!=atom+"feed")return Stop("只支持 RSS 2.0 或 Atom 订阅。");
        if(!authorized)return Stop("订阅未确认授权，不保存媒体链接。","blocked");
        var channel=rss?root.Element("channel"):root;
        if(channel==null)return Stop("缺少订阅频道。");
        XNamespace ns=rss?XNamespace.None:atom;
        string Label(XElement e)=>Text(e.Element(ns+"title")?.Value??"");
        var title=Label(channel);
        if(title.Length>240||!CorrectSeason(title,season))return Stop("订阅标题异常或季号不一致。");
        var entries=new SortedDictionary<int,FeedEntry>();
        var urls=new Dictionary<string,int>();
        int skipped=0;
        foreach(var item in channel.Elements(rss?"item":atom+"entry")){
            token.ThrowIfCancellationRequested();
            var label=Label(item);
            var n=Episode(label,true);
            var number=item.Element(itunes+"episode")?.Value;
            var series=item.Element(itunes+"season")?.Value;
            if(number!=null){
                var ep=Number(number);
                if(ep is <1 or >99999||n!=0&&n!=ep){skipped++;continue;}
                n=ep;
            }
            if(n==0||label.Length is 0 or >240||Special(label)||!CorrectSeason(label,season)||series!=null&&Number(series)!=season){
                skipped++;continue;
            }
            var links=item.Elements(rss?"enclosure":atom+"link").Where(x=>rss||(string?)x.Attribute("rel")=="enclosure")
                .Where(x=>x.Attribute("type")==null||string.Equals((string?)x.Attribute("type"),"video/mp4",StringComparison.OrdinalIgnoreCase))
                .Select(x=>(string?)x.Attribute(rss?"url":"href")??"").Where(IsDirectMp4)
                .Select(s=>new Uri(s).AbsoluteUri).Distinct().ToArray();
            if(links.Length!=1){skipped++;continue;}
            var url=links[0];
            if(entries.TryGetValue(n,out var prior)&&(prior.Mp4!=url||EditionTags.Classify("",prior.Title)!=EditionTags.Classify("",label))||urls.TryGetValue(url,out var other)&&other!=n)
                return Stop("同一集对应多份 MP4 或多集共用同一文件，暂不记录。");
            entries[n]=entry(n,label,url);urls[url]=n;
        }
        if(entries.Count==0)return Stop("没有明确集号且符合要求的 HTTPS MP4 附件。请检查季号、链接和格式。");
        bool more=channel.Elements(atom+"link").Any(x=>(string?)x.Attribute("rel")=="next");
        return new(skipped!=0||more?"partial":"ok",$"有效附件 {entries.Count} 条，跳过 {skipped} 条。"+(more?"订阅尚有后续页。":"")+"未连接媒体地址。",
            title,0,entries.Values.ToArray());
    }
}

public sealed partial class Store {
    void InitFeedMonitor()=>Exec("""
        CREATE TABLE IF NOT EXISTS feed_observation(
          source TEXT NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
          title TEXT NOT NULL,mp4 TEXT NOT NULL,first_seen INTEGER NOT NULL,
          PRIMARY KEY(source,show_id,season,episode));
        CREATE INDEX IF NOT EXISTS feed_first_seen ON feed_observation(first_seen DESC);
        """);
    public List<FeedEntry> FeedObservations(){
        InitFeedMonitor();
        using var c=Cmd("SELECT source,show_id,season,episode,title,mp4,first_seen FROM feed_observation ORDER BY first_seen DESC,source,show_id,season,episode");
        using var r=c.ExecuteReader();
        var list=new List<FeedEntry>();
        while(r.Read())list.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetString(4),r.GetString(5),new DateTimeOffset(r.GetInt64(6),TimeSpan.Zero)));
        return list;
    }
    public FeedReport ImportFeedSnapshot(string source,string show,int season,string content,bool authorized=false,CancellationToken token=default){
        var report=FeedMonitor.Parse(source,show,season,content,authorized,token);
        token.ThrowIfCancellationRequested();
        if(report.Entries.Length==0)return report;
        return Atomic(()=>CommitFeedSnapshot(source,show,season,report,token));
    }
    FeedReport CommitFeedSnapshot(string source,string show,int season,FeedReport report,CancellationToken token){
            InitFeedMonitor();
            var accepted=new List<FeedEntry>();int added=0,conflicts=0;
            foreach(var x in report.Entries){
                token.ThrowIfCancellationRequested();
                using var insert=Cmd("""
                    INSERT INTO feed_observation VALUES($0,$1,$2,$3,$4,$5,$6)
                    ON CONFLICT(source,show_id,season,episode) DO NOTHING
                    """,source,show,season,x.Episode,x.Title,x.Mp4,x.FirstSeen.UtcTicks);
                if(insert.ExecuteNonQuery()==1){added++;accepted.Add(x);continue;}
                using var c=Cmd("SELECT title,mp4,first_seen FROM feed_observation WHERE source=$0 AND show_id=$1 AND season=$2 AND episode=$3",
                    source,show,season,x.Episode);
                using var row=c.ExecuteReader();row.Read();
                if(row.GetString(1)!=x.Mp4||x.Mp4!=""&&EditionTags.Classify("",row.GetString(0))!=EditionTags.Classify("",x.Title)){conflicts++;continue;}
                accepted.Add(x with{Title=row.GetString(0),FirstSeen=new DateTimeOffset(row.GetInt64(2),TimeSpan.Zero)});
            }
            if(added!=0)Event("FEED_OBSERVED",$"{source} / {show} S{season} 新观察 {added} 集");
            token.ThrowIfCancellationRequested();
            return report with{Added=added,Entries=accepted.ToArray(),Status=conflicts==0?report.Status:"partial",
                Reason=report.Reason+(conflicts==0?"":$" 与历史附件冲突 {conflicts} 条，保留首见记录。")};
    }
}
