using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record EpisodeLine(string Name,int[] Episodes);

// Metadata only. Work is compared with the chosen result; never request it or treat it as media.
public sealed record EpisodePack(string Source,string Work,string Title,int Season,EpisodeLine[] Lines){
    const int Limit=4*1024*1024;
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,
        RespectNullableAnnotations=true,
        MaxDepth=4
    };

    public static EpisodePack Parse(string json){
        if(string.IsNullOrWhiteSpace(json)||json.Length>Limit||Encoding.UTF8.GetByteCount(json)>Limit)
            throw new InvalidDataException("请选择非空、4 MiB 以内的分集 JSON。");
        try{
            var pack=JsonSerializer.Deserialize<EpisodePack>(json.TrimStart('\uFEFF'),Options)
                ??throw new InvalidDataException("分集快照为空。");
            pack.Validate();
            return PlaybackLineBlocklist.Filter(pack);
        }catch(JsonException ex){
            throw new InvalidDataException("分集 JSON 损坏、字段重复、缺失或格式不符。",ex);
        }
    }
    static bool Label(string? text,int length)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=length&&
        text==text.Trim()&&!Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]");

    static bool IsWork(string? work){
        if(!Label(work,2048))return false;
        if(Regex.IsMatch(work!,@"\A[\w-][\w.-]{0,127}\z"))return true;
        if(Regex.IsMatch(work!,@"\Ahttps://(?:dmghg1\.com|www\.dmmiku\.com)/index\.php/vod/detail/id/[0-9]{1,18}\.html\z"))return true;
        return Regex.IsMatch(work!,@"\Ahttps://[a-zA-Z0-9.-]+/[a-zA-Z0-9_/-]+(?:\.html?)?/?\z")&&
            Uri.TryCreate(work,UriKind.Absolute,out var uri)&&uri.HostNameType==UriHostNameType.Dns&&
            uri.Host.Contains('.')&&!uri.IsLoopback&&!uri.Host.EndsWith('.')&&
            !uri.Host.EndsWith(".local",StringComparison.Ordinal)&&!uri.Host.EndsWith(".localhost",StringComparison.Ordinal);
    }
    void Validate(){
        if(Source==null||!Regex.IsMatch(Source,@"\A[A-Za-z0-9_-]{1,64}\z")||!IsWork(Work)||
            !Label(Title,512)||Season is <1 or >9999)
            throw new InvalidDataException("请核对来源代号、作品标识、标题与季号。");
        if(Lines==null||Lines.Length is 0 or >128)throw new InvalidDataException("每份快照需含 1 至 128 条线路。");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remaining=100000;
        foreach(var route in Lines){
            if(route==null||!Label(route.Name,64)||!names.Add(route.Name.Normalize(NormalizationForm.FormKC)))
                throw new InvalidDataException("线路名缺失、格式错误或重复。");
            var episodes=route.Episodes;
            if(episodes==null||episodes.Length==0||episodes.Length>remaining||episodes.Any(n=>n is <1 or >99999)||
                episodes.Distinct().Count()!=episodes.Length)
                throw new InvalidDataException("分集为空、超限、越界或同一线路内集号重复。");
            remaining-=episodes.Length;
        }
    }
    public FeedReport Select(SourceCandidate hit,string line,int offset){
        PlaybackLineBlocklist.Check(Source,line);
        // Recheck mutable arrays and packs constructed by callers, not only parsed snapshots.
        Validate();
        if(hit is not {Bound:true,Verdict:"精确" or "待确认"}||Source!=hit.Source||Work!=hit.Link||
            Season!=hit.Season||Title!=hit.Title||hit.Show==null||!Regex.IsMatch(hit.Show,@"\A[A-Za-z0-9]{1,64}\z"))
            throw new InvalidDataException("分集快照与已选作品、来源或季号不一致，请重新核对。");
        var route=Lines.SingleOrDefault(x=>x.Name==line)??throw new InvalidDataException("请选择本次快照中的线路。");
        if(offset is <-10000 or >10000||route.Episodes.Any(n=>n+offset is <1 or >99999))
            throw new InvalidDataException("偏移量须在 ±10000 内，映射后各集必须在 1 至 99999 以内。");
        var now=DateTimeOffset.UtcNow;
        var entries=route.Episodes.Order().Select(n=>new FeedEntry(Source,hit.Show,Season,n+offset,Title,"",now)).ToArray();
        return new("ok",$"{line} · {entries.Length} 集，偏移 {offset}。仅观察，不含媒体附件。",Title,0,entries);
    }
}
