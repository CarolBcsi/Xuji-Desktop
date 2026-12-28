using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.XPath;

namespace Xuji.Core;

public static partial class AnimeFlowProfiles {
    static readonly Regex Variable=new(@"(?<![A-Za-z0-9_])@([A-Za-z_][A-Za-z0-9_]*)|\{([A-Za-z_][A-Za-z0-9_]*)\}",RegexOptions.CultureInvariant);
    static readonly HashSet<string> HeaderNames=new(["apikey","authorization","x-client-info","x-region","referer","accept","content-type"],StringComparer.OrdinalIgnoreCase);

    static AnimeProfile ParseApi(JsonElement item,string name){
        var search=Child(item,"searchApiConfig");
        var request=ParseRequest(Child(search,"request"),"keyword",name);
        var p=new AnimeProfile(name,request.Url,Required(search,"listPath"),Required(search,"namePath"),Required(search,"sourcePath")){
            IsApi=true,Method=request.Method,BodyTemplate=request.Body,BodyType=request.BodyType,
            SearchQuery=request.Query,SearchHeaders=request.Headers,SourceTemplate=Field(search,"sourceTemplate")
        };
        ValidateJsonPath(p.ListPath,true);ValidateJsonPath(p.NamePath,false);ValidateJsonPath(p.LinkPath,false);

        var chapter=Child(item,"chapterApiConfig");
        if(chapter.ValueKind==JsonValueKind.Object){
            var detail=ParseRequest(Child(chapter,"request"),"source",name);
            var format=Field(chapter,"format");
            if(format.Length==0)format="nested";
            if(format is not ("nested" or "delimited"))throw new InvalidDataException("不支持此详情格式");
            var page=Child(chapter,"episodePage");
            p=p with{
                ChapterUrl=detail.Url,ChapterMethod=detail.Method,ChapterBodyTemplate=detail.Body,ChapterBodyType=detail.BodyType,
                ChapterQuery=detail.Query,ChapterHeaders=detail.Headers,ChapterFormat=format,
                RoadsPath=Field(chapter,"roadsPath"),RoadNamePath=Field(chapter,"roadNamePath"),RoadCodePath=Field(chapter,"roadCodePath"),
                EpisodesPath=Field(chapter,"episodesPath"),EpisodeNamePath=Field(chapter,"episodeNamePath"),EpisodeUrlPath=Field(chapter,"episodeUrlPath"),
                RoadNamesPath=Field(chapter,"roadNamesPath"),RoadEpisodesPath=Field(chapter,"roadEpisodesPath"),
                RoadSeparator=Field(chapter,"roadSeparator"),EpisodeSeparator=Field(chapter,"episodeSeparator"),FieldSeparator=Field(chapter,"fieldSeparator"),
                ChapterVariables=Child(chapter,"variables").ValueKind==JsonValueKind.Object?chapter.GetProperty("variables").GetRawText():"",
                EpisodePageUrl=Field(page,"url"),EpisodePageQuery=Child(page,"query").ValueKind==JsonValueKind.Object?page.GetProperty("query").GetRawText():""
            };
            if(p.RoadCodePath.Length==0)p=p with{RoadCodePath="$.code"};
            foreach(var (path,isList) in new (string Path,bool List)[]{
                (p.RoadsPath,true),(p.RoadNamePath,false),(p.RoadCodePath,false),(p.EpisodesPath,true),
                (p.EpisodeNamePath,false),(p.EpisodeUrlPath,false),(p.RoadNamesPath,false),(p.RoadEpisodesPath,false)})
                if(path.Length>0){
                    // The Liangzi detail RPC wraps the chosen item in a one-element list.
                    if(IsLiangzi(p)&&(path==p.RoadNamesPath||path==p.RoadEpisodesPath))continue;
                    ValidateJsonPath(path,isList);
                }
            if(p.ChapterFormat=="nested"&&p.EpisodeUrlPath.Length==0&&p.EpisodePageUrl.Length==0)
                throw new InvalidDataException("详情缺少播放地址路径或播放页模板");
            if(p.ChapterFormat=="delimited"&&(p.RoadNamesPath.Length==0||p.RoadEpisodesPath.Length==0))
                throw new InvalidDataException("分隔格式缺少线路字段");
            foreach(var separator in new[]{p.RoadSeparator,p.EpisodeSeparator,p.FieldSeparator})
                if(separator.Length>16||separator.Any(char.IsControl))throw new InvalidDataException("分隔符非法");
        }
        return p;
    }

    sealed record ApiRequest(string Method,string Url,string Query,string Headers,string Body,string BodyType);
    static ApiRequest ParseRequest(JsonElement request,string variable,string name){
        bool publicJson=name is "量子资源网" or "NeoSekai(需要梯子访问)" or "次元城" or "milimili";
        var method=Field(request,"method").ToUpperInvariant();
        if(method.Length==0)method="GET";
        if(method is not ("GET" or "POST"))throw new InvalidDataException("不支持此 API 方法");
        var url=Required(request,"url");
        var query=Child(request,"query");
        if(query.ValueKind==JsonValueKind.Object)
            foreach(var entry in query.EnumerateObject())
                if(!Regex.IsMatch(entry.Name,@"\A[a-zA-Z][a-zA-Z0-9_-]{0,31}\z"))throw new InvalidDataException("不支持的查询参数");
        var headers=Child(request,"headers");
        var safe=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(headers.ValueKind==JsonValueKind.Object)
            foreach(var entry in headers.EnumerateObject()){
                bool userAgent=publicJson&&entry.Name.Equals("User-Agent",StringComparison.OrdinalIgnoreCase);
                if((!userAgent&&!HeaderNames.Contains(entry.Name))||entry.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    throw new InvalidDataException("不支持的 API 请求头");
                var value=entry.Value.ToString();
                if(value.Length>512||value.Any(char.IsControl))throw new InvalidDataException("API 请求头值非法");
                // Client identity belongs to Xuji. Its HTTP layer already emits
                // application/json Accept and generates the content type from BodyType.
                if(userAgent||publicJson&&value.Equals("application/json",StringComparison.OrdinalIgnoreCase)&&
                    (entry.Name.Equals("Accept",StringComparison.OrdinalIgnoreCase)||entry.Name.Equals("Content-Type",StringComparison.OrdinalIgnoreCase)))continue;
                safe[entry.Name]=value;
            }
        var bodyType=Field(request,"bodyType");
        if(bodyType.Length==0)bodyType="none";
        if(bodyType is not ("none" or "json" or "form"))throw new InvalidDataException("不支持的请求体类型");
        var body=Child(request,"body");
        if(method=="POST"&&bodyType!="none"&&body.ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException("API 请求体必须是对象");
        var result=new ApiRequest(method,url,query.ValueKind==JsonValueKind.Object?query.GetRawText():"",
            JsonSerializer.Serialize(safe),method=="POST"&&bodyType!="none"?body.GetRawText():"",bodyType);
        _=RenderUrl(result.Url,new Dictionary<string,object?>{{variable,"1"}},true);
        return result;
    }

    internal static bool CaptchaDetected(AnimeProfile source,string text){
        if(!source.CaptchaEnabled||string.IsNullOrWhiteSpace(text)||text.Length>4*1024*1024)return false;
        if(source.CaptchaDetectValue.Length>0){
            if(source.CaptchaDetectType==2){
                if(text.Contains(source.CaptchaDetectValue,StringComparison.Ordinal))return true;
                // The site's search challenge uses a different title from its upstream rule.
                if(source.Name=="路慢慢动漫"&&text.Contains("<title>搜索验证 - 路漫漫在线动漫</title>",StringComparison.Ordinal))return true;
                return false;
            }
            if(source.CaptchaDetectType==3){
                try{return Regex.IsMatch(text,source.CaptchaDetectValue,RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1));}
                catch(Exception ex)when(ex is ArgumentException or RegexMatchTimeoutException){return false;}
            }
            return HasNode(text,source.CaptchaDetectValue);
        }
        return new[]{source.CaptchaImage,source.CaptchaButton}.Where(x=>x.Length>0).Any(x=>HasNode(text,x));
    }
    static bool HasNode(string text,string path){
        try{return HtmlTree(text).XPathSelectElements(Relative(path)).Any();}
        catch(Exception ex)when(ex is InvalidDataException or System.Xml.XmlException or System.Xml.XPath.XPathException){return false;}
    }
    public static string VerificationUrl(AnimeProfile source,string keyword){
        if(source.CaptchaPageUrl.Length==0)return SearchUrl(source,keyword);
        var raw=RenderUrl(source.CaptchaPageUrl,new Dictionary<string,object?>{{"keyword",Keyword(keyword)}},true);
        if(raw.StartsWith('/')&&!raw.StartsWith("//"))raw=new Uri(WebUrl(source.BaseUrl),raw).AbsoluteUri;
        return WebUrl(raw).AbsoluteUri;
    }

    internal static bool HasApiChapters(string name)=>UpstreamLayouts.TryGetValue(name,out var p)&&p.ChapterUrl.Length>0;
    internal static bool HasEpisodePages(string name)=>UpstreamLayouts.TryGetValue(name,out var p)&&p.ChapterUrl.Length>0&&(p.EpisodePageUrl.Length>0||IsLiangzi(p));

    public static string DetailUrl(AnimeProfile source,string id){
        if(source.ChapterUrl.Length==0)throw new InvalidDataException("此来源没有详情 API");
        var variables=SourceVariables(id);
        return WebUrl(AppendQuery(RenderUrl(source.ChapterUrl,variables,true),source.ChapterQuery,variables)).AbsoluteUri;
    }
    public static string DetailBody(AnimeProfile source,string id)=>RenderJson(source.ChapterBodyTemplate,
        source.Name=="xfdmnext"?new Dictionary<string,object?>{{"source",id}}:SourceVariables(id));
    public static string SearchBody(AnimeProfile source,string keyword)=>RenderJson(source.BodyTemplate,new Dictionary<string,object?>{{"keyword",Keyword(keyword)}});
    public static string SearchUrl(AnimeProfile source,string keyword){
        keyword=Keyword(keyword);
        var variables=new Dictionary<string,object?>{{"keyword",keyword}};
        var raw=AppendQuery(RenderUrl(source.Search,variables,true),source.SearchQuery,variables);
        if(raw.StartsWith('/')&&!raw.StartsWith("//"))raw=new Uri(WebUrl(source.BaseUrl),raw).AbsoluteUri;
        var uri=WebUrl(raw);
        var authority=source.Search.Split("://",2)[^1].Split('/','?','#')[0];
        if(authority.Contains(Marker))throw new InvalidDataException("关键词不能改变搜索域名");
        return uri.AbsoluteUri;
    }
    public static string RequestBody(AnimeProfile source,string keyword)=>SearchBody(source,keyword);
    internal static IReadOnlyDictionary<string,string> SearchHeaders(AnimeProfile source)=>RenderHeaders(source.SearchHeaders,new Dictionary<string,object?>{{"keyword","test"}});
    internal static IReadOnlyDictionary<string,string> DetailHeaders(AnimeProfile source,string id)=>RenderHeaders(source.ChapterHeaders,SourceVariables(id));
    internal static bool IsForm(AnimeProfile source,bool detail)=>(detail?source.ChapterBodyType:source.BodyType)=="form";

    static Dictionary<string,object?> SourceVariables(string id)=>new(){{"source",long.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out var number)?number:id}};
    static string RenderUrl(string template,IReadOnlyDictionary<string,object?> variables,bool encode)=>
        Variable.Replace(template,m=>{
            var key=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;
            if(!variables.TryGetValue(key,out var value))throw new InvalidDataException("缺少模板变量 "+m.Value);
            var text=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
            return encode?Uri.EscapeDataString(text):text;
        });
    static string AppendQuery(string url,string query,IReadOnlyDictionary<string,object?> variables){
        if(query.Length==0)return url;
        using var doc=Document(query,65536);
        var parts=new List<string>();
        foreach(var entry in doc.RootElement.EnumerateObject()){
            var value=RenderScalar(entry.Value,variables);
            parts.Add(Uri.EscapeDataString(entry.Name)+"="+Uri.EscapeDataString(Convert.ToString(value,CultureInfo.InvariantCulture)??""));
        }
        if(parts.Count==0)return url;
        return url+(url.Contains('?')?"&":"?")+string.Join("&",parts);
    }
    static object? RenderScalar(JsonElement value,IReadOnlyDictionary<string,object?> variables){
        if(value.ValueKind!=JsonValueKind.String)return Primitive(value);
        var text=value.GetString()??"";
        var trimmed=text.Trim();
        var exact=Variable.Match(trimmed);
        if(exact.Success&&exact.Value==trimmed){
            var key=exact.Groups[1].Success?exact.Groups[1].Value:exact.Groups[2].Value;
            if(!variables.TryGetValue(key,out var result))throw new InvalidDataException("缺少模板变量 "+trimmed);
            return result;
        }
        return RenderUrl(text,variables,false);
    }
    static string RenderJson(string template,IReadOnlyDictionary<string,object?> variables){
        if(template.Length==0)return "";
        var node=JsonNode.Parse(template)??throw new InvalidDataException("请求体模板为空");
        RenderNode(node,variables);
        return node.ToJsonString();
    }
    static void RenderNode(JsonNode? node,IReadOnlyDictionary<string,object?> variables){
        if(node==null)return;
        switch(node){
            case JsonObject obj:
                foreach(var property in obj.ToArray())RenderNode(property.Value,variables);
                break;
            case JsonArray array:
                foreach(var item in array)if(item!=null)RenderNode(item,variables);
                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                var replacement=RenderScalar(JsonDocument.Parse(JsonSerializer.Serialize(text)).RootElement,variables);
                node.ReplaceWith(replacement is null?null:JsonValue.Create(replacement));
                break;
        }
    }
    static IReadOnlyDictionary<string,string> RenderHeaders(string json,IReadOnlyDictionary<string,object?> variables){
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(json.Length==0)return result;
        using var doc=Document(json,65536);
        foreach(var entry in doc.RootElement.EnumerateObject())
            result[entry.Name]=Convert.ToString(RenderScalar(entry.Value,variables),CultureInfo.InvariantCulture)??"";
        return result;
    }
    static object? Primitive(JsonElement value)=>value.ValueKind switch{
        JsonValueKind.String=>value.GetString(),JsonValueKind.Number=>value.TryGetInt64(out var n)?n:value.GetDouble(),
        JsonValueKind.True=>true,JsonValueKind.False=>false,JsonValueKind.Null=>null,_=>value.ToString()
    };

    internal static EpisodeLine[] ReadChapters(AnimeProfile source,SourceCandidate hit,string body,
        Dictionary<(string Line,int Episode),string>? links,bool explicitLine=false){
        if(source.ChapterUrl.Length==0)throw new InvalidDataException("此来源没有详情 API");
        using var doc=Document(body,4*1024*1024);
        var root=doc.RootElement;
        if(IsLiangzi(source)){
            root=LiangziWork(root,hit);
            source=source with{RoadNamesPath="$.vod_play_from",RoadEpisodesPath="$.vod_play_url"};
        }
        var variables=SourceVariables(hit.Link);
        if(source.ChapterVariables.Length>0){
            using var map=Document(source.ChapterVariables,65536);
            foreach(var entry in map.RootElement.EnumerateObject()){
                var value=At(root,entry.Value.GetString()??"");
                if(value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)throw new InvalidDataException("详情模板变量无匹配值");
                variables[entry.Name]=Primitive(value);
            }
        }
        return source.ChapterFormat=="delimited"
            ?ReadDelimited(source,hit,root,variables,links)
            :ReadNested(source,hit,root,variables,links,explicitLine);
    }
    static bool IsLiangzi(AnimeProfile p)=>p.Name=="量子资源网"&&p.ChapterFormat=="delimited"&&
        p.RoadNamesPath=="$.list[0].vod_play_from"&&p.RoadEpisodesPath=="$.list[0].vod_play_url";

    static JsonElement LiangziWork(JsonElement root,SourceCandidate hit){
        var list=Child(root,"list");
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()!=1)
            throw new InvalidDataException("量子详情未返回唯一作品。");
        var work=list[0];
        if(TextAt(work,"$.vod_id")!=hit.Link||TextAt(work,"$.vod_name")!=hit.Title)
            throw new InvalidDataException("量子详情的编号或标题与绑定不符。");
        return work;
    }

    static bool PublicEpisode(JsonElement episode,SourceCandidate hit,string sort,out int number){
        number=0;
        if(episode.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("分集对象缺失。");
        if(episode.TryGetProperty("subject_id",out var subject)&&subject.ToString()!=hit.Link)
            throw new InvalidDataException("分集所属作品与绑定不符。");
        if(episode.TryGetProperty("type",out var type)&&type.ToString()!="0")return false;
        if(!decimal.TryParse(sort,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)||
           n is <1 or >99999||n!=decimal.Truncate(n))return false;
        number=(int)n;
        return true;
    }

    static EpisodeLine[] ReadNested(AnimeProfile source,SourceCandidate hit,JsonElement root,
        Dictionary<string,object?> variables,Dictionary<(string Line,int Episode),string>? links,bool explicitLine){
        var roads=source.RoadsPath.Length==0?new[]{root}:ReadList(root,source.RoadsPath).ToArray();
        if(roads.Length is 0 or >128)throw new InvalidDataException("详情线路数量异常");
        var result=new List<EpisodeLine>();
        for(int roadIndex=0;roadIndex<roads.Length;roadIndex++){
            var road=roads[roadIndex];
            var name=TextAt(road,source.RoadNamePath);
            if(name.Length==0)name=$"播放线路{roadIndex+1}";
            var code=TextAt(road,source.RoadCodePath);
            var episodes=ReadList(road,source.EpisodesPath).ToArray();
            if(episodes.Length is 0 or >100000)throw new InvalidDataException("详情分集数量异常");
            var labels=new List<string>();var pages=new List<(int Number,string Page)>();
            for(int episodeIndex=0;episodeIndex<episodes.Length;episodeIndex++){
                var episode=episodes[episodeIndex];
                var title=TextAt(episode,source.EpisodeNamePath);
                var rawUrl=TextAt(episode,source.EpisodeUrlPath);
                int number;
                if(source.Name is "次元城" or "milimili"){
                    // Episode titles are prose and the API may reorder the page.
                    // Only positive integral regular-episode sort values identify an episode.
                    if(!PublicEpisode(episode,hit,rawUrl,out number))continue;
                    rawUrl=number.ToString(CultureInfo.InvariantCulture);
                }else{
                    number=FlowDetails.Number(title);
                    if(number==0)number=episodeIndex+1;
                }
                labels.Add(number.ToString(CultureInfo.InvariantCulture));
                pages.Add((number,ResolvePage(source,hit,variables,rawUrl,roadIndex,episodeIndex,number,code,explicitLine)));
            }
            var line=FlowDetails.Line(name,labels);
            result.Add(line);
            if(links!=null)foreach(var page in pages)
                if(!links.TryAdd((line.Name,page.Number),page.Page))throw new InvalidDataException("线路集号重复");
        }
        return result.ToArray();
    }
    // The Giri catalogue interleaves trailers and other extras among its
    // numbered episodes. PublicVodIndex also resolves by the explicit number.
    internal static int GiriNumber(ReadOnlySpan<char> label)=>
        int.TryParse(label,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n is >0 and <=99999?n:0;
    internal static bool SameGiriWork(JsonElement root,SourceCandidate hit)=>
        hit.Provider=="girigiri愛動漫"&&hit.Source==Store.FlowId(hit.Provider)&&
        Regex.IsMatch(hit.Link,@"\A[1-9][0-9]{0,17}\z",RegexOptions.NonBacktracking)&&
        root.ValueKind==JsonValueKind.Object&&root.TryGetProperty("code",out var code)&&
        code.ValueKind==JsonValueKind.Number&&code.TryGetInt32(out int status)&&status==1&&
        root.TryGetProperty("info",out var info)&&info.ValueKind==JsonValueKind.Object&&
        info.TryGetProperty("vod_id",out var id)&&id.ValueKind is JsonValueKind.String or JsonValueKind.Number&&
        id.ToString()==hit.Link&&info.TryGetProperty("vod_name",out var title)&&title.ValueKind==JsonValueKind.String&&
        title.GetString()==hit.Title;
    static EpisodeLine[] ReadDelimited(AnimeProfile source,SourceCandidate hit,JsonElement root,
        Dictionary<string,object?> variables,Dictionary<(string Line,int Episode),string>? links){
        bool giri=source.Name=="girigiri愛動漫";
        if(giri&&!SameGiriWork(root,hit))throw new InvalidDataException("Giri 详情作品编号或标题与所选作品不符。");
        var roadSeparator=source.RoadSeparator.Length==0?"$$$":source.RoadSeparator;
        var episodeSeparator=source.EpisodeSeparator.Length==0?"#":source.EpisodeSeparator;
        var fieldSeparator=source.FieldSeparator.Length==0?"$":source.FieldSeparator;
        var names=TextAt(root,source.RoadNamesPath).Split(roadSeparator,129);
        var lists=TextAt(root,source.RoadEpisodesPath).Split(roadSeparator,129);
        if(names.Length>128||names.Length!=lists.Length)throw new InvalidDataException("详情线路名称与分组数量不符");
        var result=new List<EpisodeLine>();
        for(int roadIndex=0;roadIndex<lists.Length;roadIndex++){
            var name=names[roadIndex].Trim();if(name.Length==0)name=$"播放线路{roadIndex+1}";
            var entries=lists[roadIndex].Split(episodeSeparator,100001);
            if(entries.Length is 0 or >100000)throw new InvalidDataException("详情分集数量异常");
            var labels=new List<string>();var pages=new List<(int Number,string Page)>();
            for(int episodeIndex=0;episodeIndex<entries.Length;episodeIndex++){
                var entry=entries[episodeIndex];
                var field=entry.IndexOf(fieldSeparator,StringComparison.Ordinal);
                if(field<0)throw new InvalidDataException("分集标签缺少地址分隔符");
                var title=entry[..field];var rawUrl=entry[(field+fieldSeparator.Length)..];
                int number=giri?GiriNumber(title):FlowDetails.Number(title);
                if(giri&&number==0)continue;
                if(source.Name=="量子资源网"){
                    if(number==0)continue;
                    if(!Uri.TryCreate(rawUrl,UriKind.Absolute,out var direct)||direct.Scheme!="https"||
                       direct.IsLoopback||direct.Fragment!=""||direct.UserInfo!=""||!direct.IsDefaultPort||
                       direct.HostNameType!=UriHostNameType.Dns||rawUrl.Any(char.IsWhiteSpace)||rawUrl.Contains('\\'))
                        throw new InvalidDataException("量子分集直链须为标准 HTTPS。");
                }else if(number==0)number=episodeIndex+1;
                labels.Add(number.ToString(CultureInfo.InvariantCulture));
                pages.Add((number,ResolvePage(source,hit,variables,rawUrl,roadIndex,episodeIndex,number,"")));
            }
            if(giri&&labels.Count==0)continue;
            var line=FlowDetails.Line(name,labels);result.Add(line);
            if(links!=null)foreach(var page in pages)
                if(!links.TryAdd((line.Name,page.Number),page.Page))throw new InvalidDataException("线路集号重复");
        }
        return result.ToArray();
    }
    static IEnumerable<JsonElement> ReadList(JsonElement root,string path){
        ValidateJsonPath(path,true);
        var list=At(root,path[..^3]);
        if(list.ValueKind!=JsonValueKind.Array){
            if(Regex.IsMatch(root.GetRawText(),@"验证码|人机验证|captcha|访问受限|需要验证",RegexOptions.IgnoreCase))
                throw new InvalidDataException("站点要求验证，未将验证响应视为无分集。");
            throw new InvalidDataException("响应不含配置指定的列表");
        }
        return list.EnumerateArray();
    }
    static string TextAt(JsonElement root,string path){
        if(path.Length==0)return "";
        var value=At(root,path);
        return value.ValueKind switch{JsonValueKind.String=>value.GetString()?.Trim()??"",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False=>value.ToString(),_=>""};
    }
    static string ResolvePage(AnimeProfile source,SourceCandidate hit,Dictionary<string,object?> root,string rawUrl,
        int roadIndex,int episodeIndex,int episodeNumber,string roadCode,bool explicitLine=false){
        var variables=new Dictionary<string,object?>(root){
            ["episodeUrl"]=rawUrl,["roadIndex"]=roadIndex,["roadNumber"]=roadIndex+1,
            ["episodeIndex"]=episodeIndex,["episodeNumber"]=episodeNumber,["roadCode"]=roadCode};
        string page;
        if(source.EpisodePageUrl.Length>0)
            page=AppendQuery(RenderUrl(source.EpisodePageUrl,variables,true),source.EpisodePageQuery,variables);
        else page=rawUrl;
        if(page.Length==0)throw new InvalidDataException("分集缺少播放页地址");
        if(!Uri.TryCreate(new Uri(source.BaseUrl),page,out var uri))throw new InvalidDataException("播放页地址无效");
        if(explicitLine&&source.Name=="xfdmnext"&&roadCode.Length>0&&uri.Host=="next.xifanacg.com"&&
           !uri.Query.Contains("source=",StringComparison.OrdinalIgnoreCase)){
            uri=new Uri(uri.GetLeftPart(UriPartial.Path)+"?source="+Uri.EscapeDataString(roadCode));
        }
        if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo!=""||uri.HostNameType!=UriHostNameType.Dns)
            throw new InvalidDataException("播放页地址不安全");
        return uri.AbsoluteUri;
    }
}

