using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

internal sealed record AniChCatalog(AniChEpisode[] Rows,int[] Numbers,int Upcoming,int Unavailable,int Ambiguous,int Extra){
    internal string Summary=>string.Join("、",new[]{("未播",Upcoming),("暂无资源",Unavailable),("集号冲突",Ambiguous),("非正片",Extra)}
        .Where(x=>x.Item2>0).Select(x=>$"{x.Item1} {x.Item2} 集"));
}

public sealed record AniChEpisode(long Number,double Seconds,string Title){
    public bool? HasResource {get;init;}
    public DateTimeOffset? AirDate {get;init;}
    public string Overview {get;init;}="";
    internal bool Special {get;init;}
    internal bool Conflict {get;init;}
    internal string Issue(DateTimeOffset now)=>Conflict?"集号冲突":Special?"非正片":AirDate>now?"未播":HasResource==false?"暂无资源":"";
    internal static AniChCatalog Index(IEnumerable<AniChEpisode> items,DateTimeOffset now){
        var rows=items.Where(x=>x.Number is >=1 and <=99999).GroupBy(x=>x.Number).OrderBy(g=>g.Key)
            .Select(g=>g.Distinct().Take(2).ToArray() is [var row]?row:new AniChEpisode(g.Key,0,""){Conflict=true}).ToArray();
        var selected=rows.Where(x=>x.Issue(now)=="").Select(x=>(int)x.Number).ToArray();
        return new(rows,selected,rows.Count(x=>x.Issue(now)=="未播"),rows.Count(x=>x.Issue(now)=="暂无资源"),
            rows.Count(x=>x.Conflict),rows.Count(x=>!x.Conflict&&x.Special));
    }
}

public static partial class AniChClient {
    static InvalidDataException BadMetadata()=>new("AniCh 目录字段无效或存在冲突。");
    static int Count(JsonElement row,params ReadOnlySpan<string> names){
        int? result=null;
        foreach(var name in names){
            if(!row.TryGetProperty(name,out var field)||field.ValueKind==JsonValueKind.Null)continue;
            if(field.ValueKind!=JsonValueKind.Number||!field.TryGetInt32(out var value)||value<0||
                result!=null&&result!=value)throw BadMetadata();
            result=value;
        }
        return result??0;
    }
    static AniChItem Work(long id,string title,long episode,long total,string status)=>
        new(id,title,episode is >0 and <=99999?episode:0){
            DeclaredCount=total is >0 and <=99999&&total>=episode?(int)total:null,
            Status=status is "finale" or "released" or "returning"?status:""
        };
    static DateTimeOffset? Air(double value){
        if(value==0)return null;
        if(!double.IsFinite(value)||value is < -62135596800000 or >253402300799999)throw BadMetadata();
        return DateTimeOffset.FromUnixTimeMilliseconds((long)value);
    }
    static AniChEpisode? Episode(long number,double duration,string title,bool? status,double date,string overview,string type=""){
        if(number is <1 or >99999)return null;
        bool extra=Regex.IsMatch(type,@"^(?:sp|pv|ova|oad|trailer|preview|extra|special)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)||
            Regex.IsMatch(title,@"^\s*(?:SP|OVA|OAD|PV|预告片|預告片|特典|特别篇|特別篇)(?:\s|\d|[.：:、·]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return new(number,duration is >0 and <86400?duration:0,title){HasResource=status,AirDate=Air(date),
            Special=extra,Overview=overview.Length<=BangumiSynopsis.EpisodeLimit?overview:""};
    }
    static AniChEpisode? ReadEpisode(JsonElement row){
        var number=Count(row,"episode","number","sort");
        bool? status=null;
        if(row.TryGetProperty("status",out var field))
            status=field.ValueKind switch{
                JsonValueKind.True=>true,JsonValueKind.False=>false,JsonValueKind.Null=>null,
                JsonValueKind.Number when field.TryGetInt32(out int n)&&n is 0 or 1=>n==1,
                _=>throw BadMetadata()
            };
        double date=0;
        if(row.TryGetProperty("airdate",out var at)&&at.ValueKind!=JsonValueKind.Null&&
           (at.ValueKind!=JsonValueKind.Number||!at.TryGetDouble(out date)))throw BadMetadata();
        return Episode(number,Count(row,"duration"),Str(row,"title","name"),status,date,Str(row,"overview"),Str(row,"type"));
    }
    static AniChEpisode? ReadEpisode(byte[] bytes){
        long number=0;double seconds=0,date=0;string title="",overview="";bool? status=null;
        int seen=0;
        foreach(var (field,wire,value,body) in Proto.Read(bytes,strict:true)){
            if(field is not (1 or 2 or 3 or 4 or 8 or 9))continue;
            if((seen&(1<<field))!=0)throw BadMetadata();
            seen|=1<<field;
            switch(field,wire){
                case (1,0) when value<=1:status=value==1;break;
                case (2,0):number=value;break;
                case (3,1):date=BinaryPrimitives.ReadDoubleLittleEndian(body);break;
                case (4,0):seconds=value;break;
                case (8,2):title=Proto.Text(body);break;
                case (9,2):overview=Proto.Text(body);break;
                default:throw BadMetadata();
            }
        }
        return Episode(number,seconds,title,status,date,overview);
    }
    static AniChLine[] ReadLines(byte[] stream){
        var rows=new List<AniChLine>();
        bool standard=true;
        foreach(var (field,wire,_,bytes) in Proto.Read(stream,strict:true)){
            if(field!=1||wire!=2){standard=false;continue;}
            string url="",type="",caption="",source="";long second=0;
            int seen=0;
            foreach(var (inner,encoding,value,body) in Proto.Read(bytes,strict:true)){
                if(inner>5){standard=false;continue;}
                if((seen&(1<<inner))!=0)throw BadMetadata();
                seen|=1<<inner;
                switch(inner,encoding){
                    case (1,2):url=Proto.Text(body);break;
                    case (2,0):second=value;break;
                    case (3,2):type=Proto.Text(body);break;
                    case (4,2):caption=Proto.Text(body);break;
                    case (5,2):source=Proto.Text(body);break;
                    default:throw BadMetadata();
                }
            }
            standard&=seen==30&&second is >0 and <=99999&&url.Length>0&&caption.Length>0&&
                type.ToLowerInvariant() is "mp4" or "hls" or "m3u8" or "dash" or "flv";
            if(url.Length>0)rows.Add(new(caption,url,source,second,type));
        }
        // Preserve the local five-field variant's explicit episode and the
        // wrong-episode filter for ambiguous, mixed or unrecognised responses.
        if(!standard||rows.Count<2||rows.Select(x=>x.Episode).Distinct().Count()!=rows.Count)return rows.ToArray();
        return rows.Select(x=>x with{Sort=(int)x.Episode,Episode=0}).ToArray();
    }
}
