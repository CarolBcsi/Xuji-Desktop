using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

public sealed partial record SourceProvider {
    [JsonIgnore] internal AnimekoRule? Subscription{get;init;}
    public bool IsAnimekoRule=>Family=="Animeko"&&Id!=Store.MikanId;
    public string SubscriptionState=>IsAnimekoRule?Subscription?.State??"未核实":"";
    public bool CanLookup=>IsAnimekoRule?Subscription?.Ready==true:Store.LookupAddress(this,"测试")!=null||Id is "AniCh" or Store.MikanId;
    internal string AnimekoFormat=>Subscription is {} r?$"Animeko {r.Label} · {r.State}":"Animeko 订阅规则未核实";
}

// Only declarative public catalogue fields survive import. No headers, script,
// playback request, tracker, account key or arbitrary request body is retained.
internal sealed record AnimekoRule(string Key,string Name,string Type,int Version,int Tier,string State,
    string Pattern,[property:JsonIgnore] string Config){
    internal bool Ready=>State=="可查集";
    internal string Id=>"AK-"+Key;
    internal string Label=>Type switch{"rss"=>"RSS","web-selector"=>"网页","json-api"=>"JSON",_=>"待适配"};
    internal const string Web="css1",Feeds="bt1";
    internal static readonly string[] Groups=[Web,Feeds];
    internal static Uri Origin(string group)=>group is Web or Feeds?
        new("https://sub.creamycake.org/v1/"+group+".json"):throw new InvalidDataException("未知的 Animeko 订阅。");
    // An upstream can add entries without conferring network permissions. A
    // host migration requires an adapter update, never a redirect or a cookie.
    static readonly Dictionary<string,string> Hosts=new(StringComparer.Ordinal){
        ["xifan-dongman"]="dm1.xfdm.pro",["girigiri-ai-dongman"]="m3u8.girigirilove.com",
        ["xifan-dongman-next"]="api.xifanacg.com",["2k-dongman"]="www.mutefun.tv",
        ["dida-yingshi"]="www.didahd.xyz",["ciyuan-fangzhou"]="www.qkacg.top",
        ["mifun"]="ios.mifun.org",["qisefan"]="www.7sefun.top",["lumanman"]="www.lmm21.com",
        ["jibi-dongman"]="www.jibi.cc",["e-acg"]="www.eacg1.com",["senzhiwu-dongman"]="senfun.in",
        ["qukanba"]="11kt.net",["anime7"]="anime7.top",["dongman-gongheguo"]="www.dmghg1.com",
        ["haixing-dongman"]="www.haixingdmx.com",["yinghua-dongman"]="www.yinhuadm.xyz",
        ["dilidili"]="dilidili.io",["xinyouku"]="www.youknow.tv",["fanqie-dongman"]="www.fqdm.cc",
        ["aniwatch"]="www.aniwatch.top",["rebo-zhijia"]="www.rebozj.pro",
        ["nyaa-land"]="nyaa.land",["animegarden"]="api.animes.garden"
    };
    internal string Host=>Hosts.GetValueOrDefault(Key)??"";
    internal string DetailHost=>Key switch{
        "girigiri-ai-dongman"=>"bg.girigirilove.com","xifan-dongman-next"=>"next.xifanacg.com",_=>Host};
    internal static bool Allowed(Uri? uri,string host)=>uri is {IsAbsoluteUri:true,Scheme:"https",UserInfo:"",Fragment:"",IsDefaultPort:true}
        &&uri.IdnHost==host&&host!=""&&uri.OriginalString.Length<=2048&&!uri.OriginalString.Any(char.IsControl);
    internal Uri? SearchUrl(string text){
        if(!Ready||text.Length>180||text.Any(char.IsControl))return null;
        string keyword=text.Length==0?"test":text.Trim();
        if(Type=="rss"){
            // Only the two reviewed RSS catalogues are permitted. An HTML
            // search, download path or changed query on the same host is
            // not interchangeable with a feed.
            const string nyaa="https://nyaa.land/?page=rss&q={keyword}&c=0_0&f=0";
            // The legacy hostname permanently moved. Build the one published
            // RSS route; never follow a Location to an untrusted URL.
            const string prior="https://garden.breadio.wiki/feed.xml?filter=[{\"type\":\"动画\",\"search\":[\"{keyword}\"]}]";
            const string current="https://api.animes.garden/feed.xml?page=1&pageSize=100&search={keyword}&type=动画";
            string? route=Key switch{
                "nyaa-land" when Pattern==nyaa=>nyaa,
                "animegarden" when Pattern is prior or current=>current,
                _=>null
            };
            return Version==1&&route!=null?new Uri(route.Replace("{keyword}",Uri.EscapeDataString(keyword),StringComparison.Ordinal)):null;
        }
        if(Key is "nyaa-land" or "animegarden")return null;
        if(Key=="xifan-dongman-next")return new("https://api.xifanacg.com/rest/v1/rpc/search_animes");
        var value=Pattern.Replace("{keyword}",Uri.EscapeDataString(keyword),StringComparison.Ordinal);
        return Uri.TryCreate(value,UriKind.Absolute,out var uri)&&Allowed(uri,Host)?uri:null;
    }

    static string Text(JsonElement obj,string field)=>obj.ValueKind==JsonValueKind.Object&&
        obj.TryGetProperty(field,out var f)&&f.ValueKind==JsonValueKind.String?f.GetString()!:"";
    static string Safe(JsonElement obj,string field,int max){
        var s=Text(obj,field).Trim();
        if(s.Length==0||s.Length>max||s.Any(char.IsControl)||s.Contains("://"))throw new InvalidDataException("订阅标识或名称无效。");
        return s;
    }
    static bool Slug(string id)=>id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.');
    internal static AnimekoRule[] Parse(string group,byte[] data){
        if(group is not (Web or Feeds)||data.Length is 0 or >1048576)throw new InvalidDataException("订阅体积异常。");
        using var doc=JsonDocument.Parse(data,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("schemaVersion",out var version)||
            !version.TryGetInt32(out var schema)||schema!=2||
            !root.TryGetProperty("mediaSources",out var sources)||sources.ValueKind!=JsonValueKind.Array||
            sources.GetArrayLength() is <1 or >64)throw new InvalidDataException("Animeko 订阅版本或列表异常。");
        var rules=new Dictionary<string,AnimekoRule>(StringComparer.OrdinalIgnoreCase);
        foreach(var source in sources.EnumerateArray()){
            var key=Safe(source,"id",52);
            var type=Safe(source,"factoryId",32);
            if(!Slug(key)||!Slug(type)||!source.TryGetProperty("version",out var ver)||!ver.TryGetInt32(out int revision)||
                revision is <1 or >100000||!source.TryGetProperty("arguments",out var args)||args.ValueKind!=JsonValueKind.Object||
                (type=="rss")!=(group==Feeds))throw new InvalidDataException("订阅规则身份或版本不一致。");
            var name=Safe(args,"name",76);
            int tier=args.TryGetProperty("tier",out var n)&&n.TryGetInt32(out int rank)&&rank is >=0 and <=9?rank:2;
            var rule=new AnimekoRule(key,name,type,revision,tier,"待适配","","");
            if(args.TryGetProperty("searchConfig",out var config)&&config.ValueKind==JsonValueKind.Object)
                rule=rule.Adapt(config);
            if(!rules.TryAdd(key,rule))throw new InvalidDataException("订阅重复声明了同一来源。");
        }
        return rules.Values.ToArray();
    }
    AnimekoRule Adapt(JsonElement config){
        if(Key.StartsWith("hanime1-",StringComparison.Ordinal))return this with{State="不参与追番"};
        if(Text(config,"searchUrl").StartsWith("http://",StringComparison.OrdinalIgnoreCase))return this with{State="缺少 HTTPS"};
        if(Host=="")return this;
        if(Type=="json-api")return AnimekoApi.Adapt(this,config);
        if(Type is not ("web-selector" or "rss")||Version>(Type=="rss"?1:2))return this;
        var pattern=Text(config,"searchUrl");
        if(pattern.Length>512||pattern.Any(char.IsControl)||pattern.Split("{keyword}").Length!=2)return this;
        if(Type=="rss"&&Key is not ("nyaa-land" or "animegarden"))return this;
        if(Type=="web-selector"&&Key is "nyaa-land" or "animegarden" or "xifan-dongman-next" or "aniwatch")return this;
        var result=this with{State="可查集",Pattern=pattern};
        if(result.SearchUrl("测试")==null)return this;
        if(Type=="rss")return result;
        var clean=new Dictionary<string,object>();
        foreach(var field in config.EnumerateObject()){
            if(field.Name is "searchUrl" or "subjectFormatId" or "channelFormatId" or "rawBaseUrl"){
                if(field.Value.ValueKind!=JsonValueKind.String)return this;
                clean[field.Name]=field.Value.GetString()!;
            }else if(field.Name is "selectorSubjectFormatA" or "selectorSubjectFormatIndexed" or
                "selectorSubjectFormatJsonPathIndexed" or "selectorChannelFormatFlattened" or "selectorChannelFormatNoChannel"){
                if(field.Value.ValueKind!=JsonValueKind.Object)return this;
                var terms=new Dictionary<string,object>();
                foreach(var term in field.Value.EnumerateObject()){
                    if(term.Name is not ("selectLists" or "selectNames" or "selectLinks" or "linkTemplate" or
                       "preferShorterName" or "selectChannelNames" or "matchChannelName" or "selectEpisodeLists" or
                       "selectEpisodesFromList" or "selectEpisodeLinksFromList" or "matchEpisodeSortFromName" or
                       "selectEpisodes" or "selectEpisodeLinks"))continue;
                    if(term.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)terms[term.Name]=term.Value.GetBoolean();
                    else if(term.Value.ValueKind==JsonValueKind.String&&term.Value.GetString() is {Length:<=1024} value)
                        terms[term.Name]=value;
                    else return this;
                }
                clean[field.Name]=terms;
            }
        }
        var selected=JsonSerializer.SerializeToElement(clean);
        if(!AnimekoSelectors.Supported(selected))return this;
        return result with{Config=selected.GetRawText()};
    }
}
