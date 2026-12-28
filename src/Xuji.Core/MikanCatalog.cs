using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Xuji.Core;

// Public episode metadata only. Match the site's own Bangumi link before
// accepting episode numbers. Ignore attachments, trackers, player links and
// user-provided URLs. A mirror is not an independent second observation.
internal static class MikanCatalog {
    internal const string Host="mikanani.me";
    const string Origin="https://"+Host;
    static readonly TimeSpan MatchBudget=TimeSpan.FromMilliseconds(100);
    static Regex Pattern(string pattern)=>new(pattern,RegexOptions.NonBacktracking|
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,MatchBudget);
    static readonly Regex ItemPath=Pattern(@"\A/Home/Bangumi/([1-9][0-9]{0,8})/?\z");
    static readonly Regex SubjectLink=Pattern(@"\Ahttps?://(?:bgm\.tv|bangumi\.tv|chii\.in)/subject/([1-9][0-9]{0,8})/?\z");
    static readonly Regex Excluded=Pattern(@"特典|预告|預告|花絮|总集篇|總集篇|先行|先导|先導|番外|合集|全集|剧场版|劇場版|[0-9][-~～至][0-9]|[0-9]\.[0-9]|(?:^|[^a-z])(?:SP|PV|OVA|OAD|NCOP|NCED|CM|Special|Trailer|Preview)(?:[^a-z]|$)");
    static readonly Regex SeasonNumber=Pattern(@"(?:^|[^a-z])(?:Season\s*|S)([0-9]{1,3})(?:[^0-9]|$)");
    static readonly Regex SeasonEp=Pattern(@"(?:^|[^A-Z0-9])S([0-9]{1,3})[ ._-]*E([0-9]{1,5})(?:v[0-9]+)?(?:$|[^\p{L}0-9])");
    static readonly Regex Number=Pattern(@"(?:第\s*([0-9]{1,5})\s*[集话話]|(?:^|[\s\[(【])(?:EP?|#|[-–—]\s*)\s*([0-9]{1,5})(?:v[0-9]+)?(?:$|[\s\]\[()【】])|[\[【]([0-9]{1,3})(?:v[0-9]+)?[\]】])");
    static bool HasClass(XElement element,string name)=>
        ((string?)element.Attribute("class")??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains(name);
    static int Id(Match match)=>match.Success&&int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:0;

    internal static int[] SearchIds(string html){
        if(html.Length>4*1024*1024)throw new InvalidDataException("蜜柑搜索目录超限。");
        return AnimeFlowProfiles.HtmlTree(html).Descendants()
            .Where(e=>e.Parent?.Name=="a"&&HasClass(e,"an-info"))
            .Select(e=>Id(ItemPath.Match((string?)e.Parent!.Attribute("href")??"")))
            .Where(x=>x>0).Distinct().Take(3).ToArray();
    }
    internal static int Subject(string html){
        if(html.Length>4*1024*1024)throw new InvalidDataException("蜜柑详情超限。");
        var ids=AnimeFlowProfiles.HtmlTree(html).Descendants().Where(e=>HasClass(e,"bangumi-info")&&
            e.Value.Contains("Bangumi",StringComparison.OrdinalIgnoreCase))
            .SelectMany(e=>e.Descendants("a")).Select(e=>Id(SubjectLink.Match((string?)e.Attribute("href")??"")))
            .Where(id=>id>0).Distinct().Take(2).ToArray();
        return ids is [var subject]?subject:0;
    }

    internal static int Episode(string title,int season){
        if(title.Length is 0 or >1024||season<=0)return 0;
        title=title.Normalize(NormalizationForm.FormKC);
        if(Excluded.IsMatch(title))return 0;
        if(SeasonNumber.Matches(title).Any(m=>Id(m)!=season))return 0;
        int result=0;
        foreach(Match m in SeasonEp.Matches(title)){
            if(Id(m)!=season||!int.TryParse(m.Groups[2].Value,out int n)||n<=0||result>0&&result!=n)return 0;
            result=n;
        }
        foreach(Match m in Number.Matches(title)){
            var text=m.Groups.Cast<Group>().Skip(1).Single(g=>g.Success).Value;
            if(!int.TryParse(text,out int n)||n<=0||n>=1900&&n<=2100||n is 480 or 720 or 1080 or 2160 or 4320||
               result>0&&result!=n)return 0;
            result=n;
        }
        return result;
    }

    internal static int[] Episodes(string xml,int siteId,int season,DateTimeOffset now){
        if(siteId<=0||xml.Length is 0 or >2097152)throw new InvalidDataException("蜜柑分集目录大小异常。");
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2097152,
            IgnoreComments=true,IgnoreProcessingInstructions=true
        });
        var root=XElement.Load(reader);
        if(root.Name!="rss"||root.Elements("channel").Take(2).ToArray() is not [var channel]||
            channel.Elements("link").Take(2).ToArray() is not [var link]||
            !(link.Value==$"{Origin}/RSS/Bangumi?bangumiId={siteId}"||link.Value==$"http://{Host}/RSS/Bangumi?bangumiId={siteId}"))
            throw new InvalidDataException("蜜柑分集订阅与核实的作品不一致。");
        XNamespace mikan=Origin+"/0.1/";
        var episodes=new SortedSet<int>();
        int seen=0;
        foreach(var item in channel.Elements("item")){
            if(++seen>2048)throw new InvalidDataException("蜜柑条数超限。");
            if(item.Elements("title").Take(2).ToArray() is not [var title])continue;
            string? date=(item.Element(mikan+"torrent")?.Element(mikan+"pubDate")??item.Element("pubDate"))?.Value;
            if(date==null)continue;
            if(DateTime.TryParseExact(date,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)){
                if(local>now.ToOffset(TimeSpan.FromHours(8)).DateTime)continue;
            }else if(!DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var published)||published>now)continue;
            if(Episode(title.Value,season) is >0 and var episode)episodes.Add(episode);
        }
        return episodes.ToArray();
    }

    internal sealed record Result(int SiteId,int[] Episodes);
    internal static async Task<Result> ReadAsync(HttpClient client,int subject,int season,
        string name,int previous,DateTimeOffset now,CancellationToken token){
        if(subject<=0||season<=0||name.Length is 0 or >180||name.Any(char.IsControl)||name.Contains("://"))
            throw new InvalidDataException("蜜柑条目条件无效。");
        async Task<string> Page(string path)=>await Store.ReadLookupAsync(client,new Uri(Origin+path),false,token).ConfigureAwait(false);
        int siteId=0;
        if(previous is >0 and <=999999999){
            if(Subject(await Page($"/Home/Bangumi/{previous}").ConfigureAwait(false))==subject)siteId=previous;
        }else{
            string keyword=string.Concat(name.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?
                .EnumerateRunes().Take(19).Select(r=>r.ToString())??[]);
            if(keyword.Length==0)throw new InvalidDataException("条目标题为空。");
            var choices=SearchIds(await Page("/Home/Search?searchstr="+Uri.EscapeDataString(keyword)).ConfigureAwait(false));
            foreach(int choice in choices){
                token.ThrowIfCancellationRequested();
                if(Subject(await Page($"/Home/Bangumi/{choice}").ConfigureAwait(false))!=subject)continue;
                siteId=choice;
                break;
            }
        }
        if(siteId==0)return new(0,[]);
        var address=new Uri(Origin+"/RSS/Bangumi?bangumiId="+siteId.ToString(CultureInfo.InvariantCulture));
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.UserAgent.ParseAdd("XujiStudio/0.56 (episode catalogue)");
        request.Headers.Accept.ParseAdd("application/xml");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var h=response.Content.Headers;
        if(response.StatusCode!=System.Net.HttpStatusCode.OK||
           response.RequestMessage?.RequestUri is {} actual&&actual!=address||
           h.ContentLength is <=0 or >2097152||h.ContentRange!=null||h.ContentEncoding.Count!=0||
           h.ContentType?.MediaType?.ToLowerInvariant() is not ("application/rss+xml" or "application/xml" or "text/xml"))
            throw new InvalidDataException("蜜柑分集订阅类型或长度异常。");
        await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output=new MemoryStream();
        byte[] buffer=new byte[16384];
        while(true){
            int n=await stream.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
            if(n==0)break;
            if(output.Length+n>2097152)throw new InvalidDataException("蜜柑分集订阅超限。");
            output.Write(buffer,0,n);
        }
        if(h.ContentLength is long expected&&output.Length!=expected)throw new IOException("蜜柑分集订阅未读完整。");
        var xml=new UTF8Encoding(false,true).GetString(output.GetBuffer(),0,(int)output.Length).TrimStart('\uFEFF');
        return new(siteId,Episodes(xml,siteId,season,now));
    }
}
