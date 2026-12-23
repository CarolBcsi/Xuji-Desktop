using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A page may name the player page it embeds. Only same-site or the known player host
// is accepted; query values are never interpreted as commands or credentials.
public static class PlayerPageLink {
    // The page can have trailers, ads and mirrors. Reuse metadata only when
    // its active video is the same successful ranged MP4 response we observed.
    internal static PlayMedia WithTiming(PlayMedia media,IEnumerable<string> observations){
        if(media.RangedMp4Bytes is not (>=1048576 and <=17179869184)||media.Method!="GET"||
            media.Body!=null||media.Page==null||MediaProblem(media.Url)!=null||media.Url.Fragment!="")return media;
        double? found=null;
        foreach(var json in observations){
            if(string.IsNullOrWhiteSpace(json)||json.Length>65536)continue;
            try{
                using var list=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=5});
                if(list.RootElement.ValueKind!=JsonValueKind.Array||list.RootElement.GetArrayLength()>16)continue;
                foreach(var row in list.RootElement.EnumerateArray()){
                    if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("src",out var src)||
                        src.ValueKind!=JsonValueKind.String||!string.Equals(src.GetString(),media.Url.AbsoluteUri,StringComparison.Ordinal)||
                        !row.TryGetProperty("seconds",out var raw)||raw.ValueKind!=JsonValueKind.Number||
                        !raw.TryGetDouble(out var t)||!EpisodeDurationConsensus.Valid(t))continue;
                    if(found is double prior&&Math.Abs(prior-t)>.1)return media;
                    found=t;
                }
            }catch(JsonException){/* The document may have navigated while reading its metadata. */}
        }
        return found is null?media:media with{PlayerSeconds=found};
    }

    internal static long? Mp4Size(int status,string mime,string? contentRange){
        if(status!=206||!mime.Split(';')[0].Trim().Equals("video/mp4",StringComparison.OrdinalIgnoreCase)||
           !System.Net.Http.Headers.ContentRangeHeaderValue.TryParse(contentRange,out var r)||
           !r.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||!r.HasRange||
           r.Length is not (>=1048576 and <=17179869184)||r.From<0||r.To>=r.Length)return null;
        return r.Length;
    }
    // A successful video response on an unsupported port is a format issue.
    // Allow time for a supported alternative on this same player before returning.
    internal static bool EndUnsupported(PlayPageRequest request,long? firstUnsupported,long now,
        bool pageChecked,PlayMedia? pending)=>request.Page.IdnHost=="next.xifanacg.com"&&
        firstUnsupported is long at&&now-at>=3000&&pageChecked&&pending==null;
    // A slow player is not proof of a site restriction. Keep these distinct so
    // WatchDownload can fall back to another authorised line on ordinary timeout.
    internal static TimeoutException NoMedia(int seconds)=>new($"播放页在 {seconds} 秒内没有请求媒体地址，当前线路超时。");
    // Do not let an unusable first video element or manifest win a race with
    // a later valid player response. Never include the candidate URL in errors.
    internal static string? MediaProblem(Uri address){
        if(!address.IsAbsoluteUri||address.Scheme!="https")return "媒体未使用 HTTPS";
        if(address.UserInfo.Length!=0)return "媒体地址含有用户信息";
        if(!address.IsDefaultPort)return "媒体使用非标准端口";
        if(address.OriginalString.Length>2048)return "媒体地址超过 2048 个字符";
        if(address.OriginalString.Any(x=>char.IsWhiteSpace(x)||char.IsControl(x)))return "媒体地址含有空白或控制字符";
        try{HlsDownload.CheckAddress(address);return null;}
        catch(InvalidDataException e)when(e.Message==PlaybackLineBlocklist.Rejected){return "播放线路已屏蔽";}
        catch(InvalidDataException){return "媒体主机不符合公开地址要求";}
    }
    internal static bool Challenge(string html)=>Regex.IsMatch(html,
        @"_guard/html\.js|slider_html|正在验证浏览器|请完成人机验证|系统安全验证|请完成滑块验证|captcha-delivery|<title>\s*(Just a moment|Access Denied|验证码|人机验证|访问受限|訪問受限)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(1));
    internal static Exception? StopForHttp(int status,int retrySeconds=0)=>status switch{
        429=>new PlayRateLimitedException(TimeSpan.FromSeconds(Math.Max(0,retrySeconds))),
        401 or 403 or 407 or 412 or 451 or 456=>new InvalidDataException($"播放页或媒体拒绝访问，HTTP {status}。"),
        _=>null
    };
    static readonly Regex Block=new(@"player_aaaa\s*=\s*(\{.*?\})\s*</script>",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    internal static bool TryFallback(PlayPageRequest request,string html,PlayMedia? pending,out Uri target){
        target=request.Page;
        // FSDM embeds a player token, not a relative page. Do not replace a
        // working player or a media response with a speculative second page.
        if(request.Source=="FSDM"||pending!=null)return false;
        return TryRead(html,request.Page,out target);
    }
    public static bool TryRead(string html,Uri page,out Uri target){
        target=page;
        if(string.IsNullOrWhiteSpace(html)||html.Length>4*1024*1024)return false;
        var match=Block.Match(html);
        if(!match.Success)return false;
        try{
            using var doc=JsonDocument.Parse(match.Groups[1].Value,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
            var root=doc.RootElement;
            if(!root.TryGetProperty("url",out var raw)||raw.ValueKind!=JsonValueKind.String)return false;
            var value=raw.GetString()??"";
            var encrypt=root.TryGetProperty("encrypt",out var mode)&&mode.ValueKind is JsonValueKind.Number or JsonValueKind.String&&int.TryParse(mode.ToString(),out var n)?n:0;
            if(encrypt==1)value=Uri.UnescapeDataString(value);
            else if(encrypt==2)value=Encoding.UTF8.GetString(Convert.FromBase64String(value));
            if(value.Length is 0 or >2048||value.Any(char.IsControl)||!Uri.TryCreate(page,value,out var next))return false;
            if(!next.IsAbsoluteUri||next.Scheme!="https"||!next.IsDefaultPort||next.UserInfo!=""||next.Fragment!=""||next==page)return false;
            if(next.IdnHost!=page.IdnHost&&next.IdnHost!="next.xifanacg.com")return false;
            target=next;return true;
        }catch(Exception e)when(e is JsonException or FormatException or UriFormatException or InvalidOperationException){return false;}
    }
}
