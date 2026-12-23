using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Xuji.Core;

public sealed record AnimeProfile(string Name,string Search,string ListPath,string NamePath,string LinkPath)
{
    public string BaseUrl { get; init; } = "";
    public bool IsApi { get; init; }
    public string Method { get; init; } = "GET";
    public string BodyTemplate { get; init; } = "";
    public string BodyType { get; init; } = "";
    public string SearchQuery { get; init; } = "";
    public string SearchHeaders { get; init; } = "";
    public string SourceTemplate { get; init; } = "";
    public string ChapterUrl { get; init; } = "";
    public string ChapterMethod { get; init; } = "";
    public string ChapterBodyTemplate { get; init; } = "";
    public string ChapterBodyType { get; init; } = "";
    public string ChapterQuery { get; init; } = "";
    public string ChapterHeaders { get; init; } = "";
    public string ChapterFormat { get; init; } = "";
    public string RoadsPath { get; init; } = "";
    public string RoadNamePath { get; init; } = "";
    public string RoadCodePath { get; init; } = "";
    public string EpisodesPath { get; init; } = "";
    public string EpisodeNamePath { get; init; } = "";
    public string EpisodeUrlPath { get; init; } = "";
    public string RoadNamesPath { get; init; } = "";
    public string RoadEpisodesPath { get; init; } = "";
    public string RoadSeparator { get; init; } = "";
    public string EpisodeSeparator { get; init; } = "";
    public string FieldSeparator { get; init; } = "";
    public string ChapterVariables { get; init; } = "";
    public string EpisodePageUrl { get; init; } = "";
    public string EpisodePageQuery { get; init; } = "";
    public bool CaptchaEnabled { get; init; }
    public int CaptchaType { get; init; }
    public string CaptchaImage { get; init; } = "";
    public string CaptchaInput { get; init; } = "";
    public string CaptchaButton { get; init; } = "";
    public int CaptchaDetectType { get; init; }
    public string CaptchaDetectValue { get; init; } = "";
    public string CaptchaPageUrl { get; init; } = "";
}

// For API searches Link is an opaque source ID, not a URL.
public sealed record AnimeSearchHit(string Title,string Link);

/// Offline adapter: no requests, script execution, request headers or playback resolution.
public static partial class AnimeFlowProfiles
{
    internal const string NeoSekai="NeoSekai(需要梯子访问)";
    internal const string Dmxq="大米星球";
    public static string[] KnownNames => ["七色动漫","AGE动漫","girigiri愛動漫","xfdmnext"];
    public static string[] KnownTypes => ["XPath","XPath","GET JSON","POST JSON"];
    // Only reviewed, embedded resources can define online search destinations.
    static readonly Lazy<IReadOnlyDictionary<string,AnimeProfile>> LayoutCache = new(LoadLayouts);
    internal static IReadOnlyDictionary<string,AnimeProfile> UpstreamLayouts => LayoutCache.Value;

    static IReadOnlyDictionary<string,AnimeProfile> LoadLayouts()
    {
        var assembly = typeof(AnimeFlowProfiles).Assembly;
        var profiles = new Dictionary<string,AnimeProfile>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Xuji.Flow.",StringComparison.Ordinal) && n.EndsWith(".json",StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            var p = Parse(reader.ReadToEnd()).Single();
            // Older offline snapshots omit the surrounding page containers.
            if (p.Name == "七色动漫") p = p with { ListPath = "//div[@class='video anim']" };
            // The previous MX endpoint now permanently redirects to this canonical origin.
            if(p.Name=="MX动漫")p=p with{BaseUrl="https://www.880nnn.com/",Search=p.Search.Replace("https://www.dcc3.com/","https://www.880nnn.com/")};
            profiles.Add(p.Name,p);
        }
        return profiles.AsReadOnly();
    }

    internal static AnimeProfile? OfflineLayout(string name) => UpstreamLayouts.GetValueOrDefault(name);
    const string Marker = "{keyword}";
    static readonly JsonDocumentOptions Options = new() { MaxDepth = 32, AllowDuplicateProperties = false };

    public static AnimeProfile[] Parse(string json)
    {
        using var doc = Document(json, 1024 * 1024);
        var root = doc.RootElement;
        JsonElement[] rows = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
        if (rows.Length is 0 or > 128) throw new InvalidDataException("应导入 1 至 128 个源");
        var profiles = rows.Select(ParseOne).ToArray();
        if (profiles.DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Count() != profiles.Length)
            throw new InvalidDataException("源名重复，请分开导入或重命名");
        return profiles;
    }

    static AnimeProfile ParseOne(JsonElement item)
    {
        var name = Required(item,"name");
        if (name.Length > 96) throw new InvalidDataException("源名过长");
        var mode = Field(item,"searchMode");
        AnimeProfile p;
        if (mode is "" or "xpath")
        {
            p = new(name, Required(item,"searchUrl"), Required(item,"searchList"),
                Required(item,"searchName"), Required(item,"searchLink"));
            ValidateXPath(p.ListPath,true);
            ValidateXPath(p.NamePath,false);
            ValidateXPath(p.LinkPath,false);
        }
        else if (mode == "api") p = ParseApi(item,name);
        else throw new InvalidDataException("不支持此搜索模式");
        var anti=Child(item,"antiCrawlerConfig");
        if(anti.ValueKind==JsonValueKind.Object){
            p=p with{
                CaptchaEnabled=anti.TryGetProperty("enabled",out var enabled)&&enabled.ValueKind==JsonValueKind.True,
                CaptchaType=anti.TryGetProperty("captchaType",out var type)&&type.TryGetInt32(out var typeValue)?typeValue:1,
                CaptchaImage=Field(anti,"captchaImage"),CaptchaInput=Field(anti,"captchaInput"),CaptchaButton=Field(anti,"captchaButton"),
                CaptchaDetectType=anti.TryGetProperty("captchaDetectType",out var detect)&&detect.TryGetInt32(out var detectValue)?detectValue:1,
                CaptchaDetectValue=Field(anti,"captchaDetectValue"),CaptchaPageUrl=Field(anti,"captchaPageUrl")
            };
            foreach(var selector in new[]{p.CaptchaImage,p.CaptchaInput,p.CaptchaButton})
                if(selector.Length>0)ValidateXPath(selector,false);
        }
        var baseUrl = Field(item,"baseUrl");
        if (baseUrl.Length == 0) baseUrl = WebUrl(p.Search.Replace(Marker,"test")).GetLeftPart(UriPartial.Authority) + "/";
        p = p with { BaseUrl = WebUrl(baseUrl).AbsoluteUri };
        if (!(p.Search + p.BodyTemplate + p.SearchQuery).Contains(Marker)) throw new InvalidDataException("缺少 {keyword}");
        _ = SearchUrl(p,"test");
        if(name is Dmxq or NeoSekai){
            string origin=name==Dmxq?"https://www.dmxq30.com/":"https://neosek.ai/";
            if(p.BaseUrl!=origin||!SearchUrl(p,"test").StartsWith(origin,StringComparison.Ordinal)||
               name==NeoSekai&&p.SourceTemplate!=origin+"anime/{source}")
                throw new InvalidDataException("搜索或作品地址与内置站点不符。");
        }
        if (p.ChapterUrl.Length > 0) _ = DetailUrl(p,"1");
        return p;
    }

    static string Keyword(string value) => value.Trim() is { Length: > 0 and <= 256 } text && !text.Any(char.IsControl)
        ? text : throw new InvalidDataException("请输入 1 至 256 字的搜索词");

    static Uri WebUrl(string value)
    {
        if (value.Length > 4096 || value.Contains('\\') || value.Any(char.IsControl) ||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns ||
            Regex.IsMatch(Uri.UnescapeDataString(uri.Query), @"(?i)[?&][^=&]*(token|cookie|pass|key(?!word)|secret|auth|session|sign)[^=&]*="))
            throw new InvalidDataException("需要不含凭据的 HTTPS 搜索地址");
        return uri;
    }

    public static AnimeSearchHit[] ReadResults(AnimeProfile source,string html)
    {
        if (html.Length > 4 * 1024 * 1024) throw new InvalidDataException("超过 4 Mi 字符的快照不予解析");
        var rows = (source.IsApi ? ApiRows(source,html) : HtmlRows(source,html))
            .Where(h => h.Title.Length is > 0 and <= 512 && h.Link.Length > 0)
            .Distinct().Take(501).ToArray();
        if (rows.Length > 500 || rows.DistinctBy(x => x.Link).Count() != rows.Length)
            throw new InvalidDataException("结果超限或同一标识存在多个标题，请核对来源。");
        return rows;
    }

    static JsonDocument Document(string text,int max)
    {
        if (text.Length > max) throw new InvalidDataException("JSON 文件过大");
        try { return JsonDocument.Parse(text.TrimStart('\uFEFF'),Options); }
        catch (JsonException error) { throw new InvalidDataException("JSON 格式错误或字段重复",error); }
    }

    static JsonElement Child(JsonElement obj,string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key,out var v) ? v : default;
    static string Field(JsonElement obj,string key) =>
        Child(obj,key) is { ValueKind: JsonValueKind.String } v ? v.GetString()!.Trim() : "";
    static string Required(JsonElement obj,string key) =>
        Field(obj,key) is { Length: > 0 } value && !value.Any(char.IsControl)
            ? value : throw new InvalidDataException("配置缺失或非法：" + key);
    static bool TryGetPositive(this JsonElement field,out int value)
    {
        value = 0;
        return field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out value) && value > 0;
    }
    static void ValidateJsonPath(string path,bool list)
    {
        if (path.Length > 200 || !Regex.IsMatch(path, list ? @"^\$(?:\.[\w-]+)*\[\*\]$" : @"^\$(?:\.[\w-]+)+$"))
            throw new InvalidDataException("只支持字段路径及列表结尾的 [*]");
    }

    static JsonElement At(JsonElement item,string path)
    {
        foreach (var key in path[1..].Split('.',StringSplitOptions.RemoveEmptyEntries)) item = Child(item,key);
        return item;
    }

    static IEnumerable<AnimeSearchHit> ApiRows(AnimeProfile source,string snapshot)
    {
        ValidateJsonPath(source.ListPath,true);
        ValidateJsonPath(source.NamePath,false);
        ValidateJsonPath(source.LinkPath,false);
        using var doc = Document(snapshot,4 * 1024 * 1024);
        var list = At(doc.RootElement,source.ListPath[..^3]);
        if(list.ValueKind!=JsonValueKind.Array){
            if(Regex.IsMatch(snapshot,@"验证码|人机验证|captcha|访问受限|需要验证",RegexOptions.IgnoreCase))
                throw new InvalidDataException("站点要求验证，未将验证响应视为无结果。");
            throw new InvalidDataException("响应不含配置指定的列表");
        }
        foreach (var row in list.EnumerateArray())
        {
            var title = At(row,source.NamePath);
            var id = At(row,source.LinkPath);
            if(title.ValueKind!=JsonValueKind.String||id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))continue;
            var value=id.ToString();
            if(source.Name==NeoSekai&&!Regex.IsMatch(value,@"\A[A-Za-z0-9_-]{1,128}\z",RegexOptions.NonBacktracking))continue;
            if(source.SourceTemplate.Length==0){
                if(Regex.IsMatch(value,@"\A[\w.-]{1,128}\z"))yield return new(title.GetString()!.Trim(),value);
                continue;
            }
            var rendered=RenderUrl(source.SourceTemplate,new Dictionary<string,object?>{{"source",value}},true);
            if(Uri.TryCreate(new Uri(source.BaseUrl),rendered,out var link)&&link.Scheme=="https"&&
               (source.Name!=NeoSekai||link.AbsoluteUri=="https://neosek.ai/anime/"+value))
                yield return new(title.GetString()!.Trim(),link.AbsoluteUri);
        }
    }

    // The bundled XPath profiles need only child steps, positions, attribute equality,
    // and text()/@href. Do not expose an arbitrary XPath interpreter to config files.
    static void ValidateXPath(string path,bool list)
    {
        if (path.Length is 0 or > 400) throw new InvalidDataException("XPath 长度不符");
        if (path.StartsWith('.')) path = path[1..];
        var steps = new List<string>();
        var current = new StringBuilder();
        int brackets = 0;
        char quote = '\0';
        foreach(char ch in path){
            if(quote!='\0'){current.Append(ch);if(ch==quote)quote='\0';continue;}
            if(ch is '\'' or '"'){quote=ch;current.Append(ch);continue;}
            if(ch=='['){brackets++;current.Append(ch);continue;}
            if(ch==']'){if(--brackets<0)throw new InvalidDataException("不支持的搜索 XPath");current.Append(ch);continue;}
            if(ch=='/'&&brackets==0){if(current.Length>0){steps.Add(current.ToString().Trim());current.Clear();}continue;}
            current.Append(ch);
        }
        if(quote!='\0'||brackets!=0)throw new InvalidDataException("不支持的搜索 XPath");
        if(current.Length>0)steps.Add(current.ToString().Trim());
        if (steps.Count is 0 or > 20) throw new InvalidDataException("XPath 层级过深");
        for (int i = 0; i < steps.Count; i++)
        {
            // Upstream dmxq uses an arbitrary container tag with an exact id.
            // Keep bare wildcards, unions and arbitrary predicates disallowed.
            if(i==0&&list&&Regex.IsMatch(steps[i],"""\A\*\[@id=(?:'[a-zA-Z0-9_-]{1,96}'|"[a-zA-Z0-9_-]{1,96}")\]\z"""))continue;
            if (!list && i == steps.Count - 1 && (steps[i] == "text()" || Regex.IsMatch(steps[i],@"^@[a-z][\w-]*$"))) continue;
            if (!Regex.IsMatch(steps[i],"""^[a-z][a-z0-9_-]*(?:\[(?:[1-9][0-9]{0,3}|@[a-z][\w-]*\s*=\s*(?:'[^']{0,128}'|"[^"]{0,128}")|contains\(\s*@[a-z][\w-]*\s*,\s*(?:'[^']{1,128}'|"[^"]{1,128}")\s*\))\])?$"""))
                throw new InvalidDataException("不支持的搜索 XPath");
        }
    }

    static string Relative(string path) => path.StartsWith('.') ? path : path.StartsWith('/') ? "." + path : "./" + path;

    static string Value(XElement row,string path,bool link)
    {
        var results = (IEnumerable<object>) row.XPathEvaluate(Relative(path));
        foreach (var result in results)
        {
            var value = result switch
            {
                XElement e => link ? e.Attribute("href")?.Value : e.Value,
                XAttribute a => a.Value,
                XText t => t.Value,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return "";
    }

    static IEnumerable<AnimeSearchHit> HtmlRows(AnimeProfile source,string html)
    {
        ValidateXPath(source.ListPath,true);
        ValidateXPath(source.NamePath,false);
        ValidateXPath(source.LinkPath,false);
        var root = WebUrl(source.BaseUrl.Length > 0 ? source.BaseUrl : SearchUrl(source,"test"));
        var tree = HtmlTree(html);
        int count = 0;
        foreach (var row in tree.XPathSelectElements(Relative(source.ListPath)))
        {
            if (++count > 2000) throw new InvalidDataException("搜索页候选节点过多。");
            var href = Value(row,source.LinkPath,true);
            if(source.Name=="AGE动漫"&&root.Host=="www.agedm.io"&&Regex.IsMatch(href,@"\Ahttp://www\.agedm\.io/detail/[0-9]+\z"))
                href="https"+href[4..];
            if (href.Length is 0 or > 2048 || href.StartsWith('#') || href.Contains('\\') || href.Any(char.IsControl)
                || !Uri.TryCreate(root,href,out var uri) || uri.Scheme != root.Scheme || uri.Authority != root.Authority) continue;
            try { WebUrl(uri.AbsoluteUri); } catch (InvalidDataException) { continue; }
            if(source.Name==Dmxq&&(uri.Host!="www.dmxq30.com"||!uri.IsDefaultPort||uri.Query.Length!=0||
                !Regex.IsMatch(uri.AbsolutePath,@"\A/[a-zA-Z0-9_./-]{1,200}\z")||uri.AbsolutePath=="/"))continue;
            // KIKU puts a category badge inside the link, but keeps the full title in its attribute.
            var title = source.Name=="动漫KIKU" && source.NamePath.EndsWith("/a",StringComparison.Ordinal)
                ? Value(row,source.NamePath+"/@title",false) : "";
            yield return new(title.Length>0 ? title : Value(row,source.NamePath,false),uri.AbsoluteUri);
        }
    }

    static readonly Regex Attribute = new(
        """(?:^|\s)([a-zA-Z][a-zA-Z0-9_-]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s'"<>]+))""",
        RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(250));
    static readonly HashSet<string> VoidTags = ["area","base","br","col","embed","hr","img","input","link","meta","param","source","track","wbr"];

    // Construct only an inert, bounded tree. No DTD, external entities, script, CSS or base resolution.
    internal static XElement HtmlTree(string html,bool keepPageTitle=false)
    {
        var root = new XElement("document");
        var current = root;
        int index = 0, depth = 0, nodes = 0;
        while (index < html.Length)
        {
            if (++nodes > 120000) throw new InvalidDataException("HTML 节点过多");
            if (html[index] != '<')
            {
                int next = html.IndexOf('<',index);
                if (next < 0) next = html.Length;
                current.Add(WebUtility.HtmlDecode(html[index..next]));
                index = next;
                continue;
            }
            if (html.AsSpan(index).StartsWith("<!--"))
            {
                int end = html.IndexOf("-->",index+4,StringComparison.Ordinal);
                if (end < 0) break;
                index = end+3;
                continue;
            }
            var start = ++index;
            char quote = '\0';
            for (; index < html.Length; index++)
            {
                char ch = html[index];
                if (quote != '\0') { if (ch == quote) quote = '\0'; }
                else if (ch is '"' or '\'') quote = ch;
                else if (ch == '>') break;
            }
            if (index == html.Length) break;
            string tag = html[start..index++].Trim();
            if (tag.Length > 65536) throw new InvalidDataException("HTML 标签过长");
            bool closing = tag.StartsWith('/');
            if (closing) tag = tag[1..];
            int length = 0;
            while (length < tag.Length && (char.IsAsciiLetterOrDigit(tag[length]) || tag[length] is '-' or '_')) length++;
            if (length == 0 || !char.IsAsciiLetter(tag[0])) continue;
            var name = tag[..length].ToLowerInvariant();
            if (closing)
            {
                if (current.AncestorsAndSelf(name).FirstOrDefault()?.Parent is { } parent)
                {
                    current = parent;
                    depth = parent.Ancestors().Count();
                }
                continue;
            }
            if (name is "script" or "style" or "textarea" or "title")
            {
                int end = html.IndexOf("</"+name+">",index,StringComparison.OrdinalIgnoreCase);
                if (end < 0) break;
                  if(keepPageTitle&&name=="title"&&current.AncestorsAndSelf("head").Any())
                      current.Add(new XElement("title",WebUtility.HtmlDecode(html[index..end])));
                index = end + name.Length + 3;
                continue;
            }
            if (name == "li" && current.Name == "li") { current = current.Parent!; depth--; }
            var child = new XElement(name);
            foreach (Match match in Attribute.Matches(tag))
            {
                var key = match.Groups[1].Value.ToLowerInvariant();
                if (key == "xmlns" || key.StartsWith("on") || child.Attribute(key) != null) continue;
                var raw = match.Groups[2].Success ? match.Groups[2] : match.Groups[3].Success ? match.Groups[3] : match.Groups[4];
                child.SetAttributeValue(key, WebUtility.HtmlDecode(raw.Value));
            }
            current.Add(child);
            if (VoidTags.Contains(name) || tag.EndsWith('/')) continue;
            if (++depth > 100) throw new InvalidDataException("HTML 嵌套过深");
            current = child;
        }
        return root;
    }
}

