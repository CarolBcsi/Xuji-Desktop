using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.XPath;

namespace Xuji.Core;

// Inert, local chapter metadata only. The envelope is our own format, not an upstream API.
public static class FlowDetails
{
    sealed record Snapshot(string Work,string Title,int Season,JsonElement Payload);
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase, AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, MaxDepth=32,
        RespectRequiredConstructorParameters=true, RespectNullableAnnotations=true
    };
    static readonly Regex Label=new(@"\A(?:(?:EP(?:ISODE)?\.? *)?([0-9]{1,5})|(?:第 *)?([0-9]{1,5}) *[集話话])\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    const int Limit=4*1024*1024;

    public static EpisodePack Parse(SourceCandidate hit,string raw)
    {
        if(hit is not {Bound:true,Verdict:"精确" or "待确认"}||
           (!AnimeFlowProfiles.KnownNames.Contains(hit.Provider)&&!Store.SupportsFlowPage(hit.Provider)&&!AnimeFlowProfiles.HasApiChapters(hit.Provider))||
           hit.Source!="AF"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hit.Provider.ToUpperInvariant())))[..16])
            throw new InvalidDataException("请先绑定受支持的 AnimeFlow 内置源作品。");
        if(string.IsNullOrWhiteSpace(raw)||raw.Length>Limit||Encoding.UTF8.GetByteCount(raw)>Limit)
            throw new InvalidDataException("请选择非空、4 MiB 以内的分集详情 JSON。");
        try{
            var snapshot=JsonSerializer.Deserialize<Snapshot>(raw.TrimStart('\uFEFF'),Options);
            if(snapshot==null||snapshot.Work!=hit.Link||snapshot.Title!=hit.Title||snapshot.Season!=hit.Season)
                throw new InvalidDataException("详情的作品标识、标题或季号与已绑定结果不符。");
            var payload=snapshot.Payload;
            var lines=hit.Provider switch {
                "七色动漫" or "AGE动漫"=>Html(payload,hit.Provider=="七色动漫"),
                "girigiri愛動漫"=>Delimited(payload.GetProperty("info"),hit),
                "xfdmnext"=>Nested(payload,hit),
                _ when AnimeFlowProfiles.HasApiChapters(hit.Provider)=>AnimeFlowProfiles.ReadChapters(
                    AnimeFlowProfiles.UpstreamLayouts[hit.Provider],hit,payload.GetRawText(),null),
                _=>Store.FlowChapters(hit,hit.Provider=="花子动漫"?payload.GetRawText():Text(payload))
            };
            if(lines.Length==0)throw new InvalidDataException("未发现线路，请检查详情格式。");
            var pack=new EpisodePack(hit.Source,hit.Link,hit.Title,hit.Season,lines);
            // Reuse the shared limits, normalized-name uniqueness and binding checks.
            _=pack.Select(hit,lines[0].Name,0);
            return pack;
        }catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException or
            ArgumentException or RegexMatchTimeoutException or System.Xml.XmlException){
            throw new InvalidDataException("无法读取分集详情，请核对本地外壳、字段类型及来源格式。");
        }
    }

    static string Text(JsonElement value)=>value.GetString()??throw new InvalidDataException("分集详情缺少文本。");
    static void MatchIdentity(JsonElement obj,SourceCandidate hit,string id,string title)
    {
        if((obj.TryGetProperty(id,out var key)&&
            (key.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)||key.ToString()!=hit.Link))||
           (obj.TryGetProperty(title,out var name)&&Text(name)!=hit.Title)||
           (obj.TryGetProperty("season",out var season)&&(!season.TryGetInt32(out int n)||n!=hit.Season)))
            throw new InvalidDataException("详情内的作品信息与所选结果不符。");
    }

    internal static int Number(string label){
        if(label.Length>64)return 0;
        var match=Label.Match(label.Trim().Normalize(NormalizationForm.FormKC));
        return match.Success?int.Parse(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value):0;
    }
    internal static EpisodeLine Line(string name,IEnumerable<string> labels)
    {
        name=name.Trim().Normalize(NormalizationForm.FormKC);
        if(!Regex.IsMatch(name,@"\A[A-Za-z0-9]{1,16}\.[0-9]{1,6}\z")&&!Regex.IsMatch(name,@"\A[\p{L}\p{N} _()【】·-]{1,64}\z"))
            throw new InvalidDataException("线路名为空、过长或含不支持的字符。");
        var numbers=new SortedSet<int>();
        int count=0;
        foreach(string label in labels){
            if(++count>100000)throw new InvalidDataException("线路分集数量超限。");
            int n=Number(label);
            if(n>0&&!numbers.Add(n))throw new InvalidDataException("同一线路有重复集号，请核对正片。");
        }
        if(numbers.Count==0)throw new InvalidDataException("有线路没有可识别的正片集号。");
        return new(name,numbers.ToArray());
    }

    static EpisodeLine[] Html(JsonElement payload,bool seven)
    {
        var tree=AnimeFlowProfiles.HtmlTree(Text(payload));
        string titles=seven?".//div[@class='chat']//div[@class='chat-header anim']/span":".//ul[@class='nav nav-pills']//button";
        string lists=seven?".//div[@class='chat']//div[@class='message-container vod-play-list-container']":".//div[@class='tab-content']//ul";
        var names=tree.XPathSelectElements(titles).Take(129).ToArray();
        var groups=tree.XPathSelectElements(lists).Take(129).ToArray();
        if(names.Length>128||names.Length!=groups.Length)throw new InvalidDataException("详情线路数超限或与名称数量不符。");
        return groups.Select((group,i)=>Line(names[i].Value,
            group.XPathSelectElements(seven?"./span/a":".//a").Select(a=>a.Value))).ToArray();
    }

    static EpisodeLine[] Nested(JsonElement payload,SourceCandidate hit)
    {
        MatchIdentity(payload,hit,"id","title");
        var sources=payload.GetProperty("sources");
        if(sources.GetArrayLength()>128)throw new InvalidDataException("详情线路数超限。");
        return sources.EnumerateArray().Select(s=>Line(Text(s.GetProperty("name")),
            s.GetProperty("episodes").EnumerateArray().Select(e=>Text(e.GetProperty("title"))))).ToArray();
    }

    static EpisodeLine[] Delimited(JsonElement info,SourceCandidate hit)
    {
        MatchIdentity(info,hit,"vod_id","vod_name");
        var names=Text(info.GetProperty("vod_play_from")).Split("$$$",129);
        var lists=Text(info.GetProperty("vod_play_url")).Split("$$$",129);
        if(names.Length>128||names.Length!=lists.Length)throw new InvalidDataException("详情线路数超限或与名称数量不符。");
        return lists.Select((list,i)=>Line(names[i],Labels(list))).ToArray();
    }

    static IEnumerable<string> Labels(string list)
    {
        int index=0;
        while(index<list.Length){
            int end=list.IndexOf('#',index);
            if(end<0)end=list.Length;
            int field=list.IndexOf('$',index,end-index);
            if(field<=index)throw new InvalidDataException("分集标签缺失或分隔符不符。");
            yield return list[index..field]; // Never extract the trailing field.
            index=end+1;
        }
    }
}
