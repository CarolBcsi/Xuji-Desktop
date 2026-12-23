using System.Globalization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Inert, finite media playlists only. The caller must also disable redirects
// and check the HTTP status and final request URI of every response.
public sealed record PublicVodPlaylist(Uri[] Segments,double Seconds) {
    const string Origin="https://akua.girigirilove.com/";
    const string FileName=@"[a-zA-Z0-9_~-][a-zA-Z0-9_.~-]*";
    static readonly Regex ManifestPath=new(@"\A(?:"+FileName+@"/)*"+FileName+@"\.m3u8\z",RegexOptions.NonBacktracking);
    static readonly Regex SegmentName=new(@"\A"+FileName+@"\.ts\z",RegexOptions.NonBacktracking);
    static readonly Regex Duration=new(@"\A#EXTINF:([0-9]{1,3}(?:\.[0-9]{1,9})?),\z",RegexOptions.NonBacktracking);

    public static PublicVodPlaylist Parse(Uri manifest,string text){
        if(manifest is not {IsAbsoluteUri:true}||manifest.OriginalString.Length>2048||
           !manifest.OriginalString.StartsWith(Origin,StringComparison.Ordinal)||
           manifest.OriginalString.Contains("..",StringComparison.Ordinal)||
           !ManifestPath.IsMatch(manifest.OriginalString[Origin.Length..])||
           manifest.AbsoluteUri!=manifest.OriginalString)
            throw new InvalidDataException("只接受指定公开站点的无参数 HTTPS 点播清单。");
        if(text is not {Length:>0 and <=1048576})
            throw new InvalidDataException("点播清单为空或过大。");
        for(int i=0;i<text.Length;i++){
            char ch=text[i];
            if(ch=='\n'||ch=='\r'&&i+1<text.Length&&text[i+1]=='\n')continue;
            if(ch<'!'||ch>'~')throw new InvalidDataException("点播清单含非标准换行或字符。");
        }
        var directory=manifest.AbsoluteUri[..(manifest.AbsoluteUri.LastIndexOf('/')+1)];
        var segments=new List<Uri>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        bool header=false,ended=false;
        decimal pending=0,total=0;
        var tags=new HashSet<string>(StringComparer.Ordinal);
        ulong target=0;
        foreach(var raw in text.AsSpan().EnumerateLines()){
            if(raw.Length>512)throw new InvalidDataException("点播清单行过长。");
            var line=raw.ToString();
            if(!header){
                if(line!="#EXTM3U")throw new InvalidDataException("未识别点播清单头。");
                header=true;continue;
            }
            if(line.Length==0)continue;
            if(ended)throw new InvalidDataException("点播清单结束后仍有内容。");
            if(pending>0){
                if(line.Length>255||line.Contains("..",StringComparison.Ordinal)||!SegmentName.IsMatch(line)||
                   !seen.Add(line)||segments.Count>=6000||directory.Length+line.Length>2048)
                    throw new InvalidDataException("只接受同目录、不重复的普通相对 TS 文件名。");
                var uri=new Uri(manifest,line);
                if(uri.AbsoluteUri!=directory+line)throw new InvalidDataException("点播分片目录发生变化。");
                segments.Add(uri);
                total+=pending;pending=0;
                if(total>21600)throw new InvalidDataException("点播总时长超过上限。");
                continue;
            }
            if(line=="#EXT-X-ENDLIST"){ended=true;continue;}
            if(line.StartsWith("#EXTINF:",StringComparison.Ordinal)){
                var m=Duration.Match(line);
                if(target==0||!m.Success||
                   !decimal.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out pending)||
                   pending<=0||decimal.Round(pending,0,MidpointRounding.AwayFromZero)>target)
                    throw new InvalidDataException("点播分片时长无效或超过声明范围。");
                continue;
            }
            int colon=line.IndexOf(':');
            if(segments.Count!=0||colon<1||!tags.Add(line[..colon])||
               !ulong.TryParse(line.AsSpan(colon+1),NumberStyles.None,CultureInfo.InvariantCulture,out var n)||
               line.AsSpan(colon+1).ContainsAnyExceptInRange('0','9'))
                throw new InvalidDataException("清单标签不受支持、位置不符或重复。");
            switch(line[..colon]){
                case "#EXT-X-TARGETDURATION" when n is >0 and <=120:target=n;break;
                case "#EXT-X-MEDIA-SEQUENCE" when n<=ulong.MaxValue-6000:break;
                case "#EXT-X-VERSION" when n is >0 and <=10:break;
                default:throw new InvalidDataException("不支持的点播标签，不处理加密、嵌套或外部资源。");
            }
        }
        if(!ended||pending!=0||segments.Count==0)
            throw new InvalidDataException("清单不是完整的有限点播，未接收分片。");
        return new(segments.ToArray(),(double)total);
    }
}
