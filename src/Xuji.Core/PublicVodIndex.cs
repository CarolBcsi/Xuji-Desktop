using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record PublicVodTarget(string Show,int Subject,int Work,string Title,int SiteEpisode,int Episode,string Line);

public static class PublicVodIndex
{
    const int SizeLimit=4*1024*1024;
    static readonly HttpClient Client=new(new SourceNetwork()){Timeout=TimeSpan.FromSeconds(16),MaxResponseContentBufferSize=SizeLimit};

    public static async Task<Uri> ResolveAsync(PublicVodTarget target,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate(target);
        var address=new Uri("https://m3u8.girigirilove.com/api.php/Vod/get_detail?vod_id="+
            target.Work.ToString(CultureInfo.InvariantCulture));
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("Xuji/0.52");
        using var response=await Client.SendAsync(request,token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri!=address||
           response.Headers.Location!=null||response.Headers.Contains("Set-Cookie"))
            throw new InvalidDataException($"公开作品详情不可用（HTTP {(int)response.StatusCode}），不跟随跳转或使用登录态。");
        var body=await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Parse(target,body);
    }

    static void Validate(PublicVodTarget t)
    {
        if(t is not {Subject:>0,Work:>0,SiteEpisode:>0,Episode:>0}||
           string.IsNullOrWhiteSpace(t.Show)||string.IsNullOrWhiteSpace(t.Title)||
           string.IsNullOrWhiteSpace(t.Line)||t.Line.Trim()!=t.Line||t.Line.Contains('$'))
            throw new InvalidDataException("请先核对作品、条目、线路与分集映射。");
        PlaybackLineBlocklist.Check(Store.FlowId("girigiri愛動漫"),t.Line);
    }

    // The catalog uses site episode labels, not local season numbers or array positions.
    internal static Uri Parse(PublicVodTarget target,ReadOnlyMemory<byte> body)
    {
        Validate(target);
        if(body.Length is 0 or >SizeLimit)throw new InvalidDataException("公开作品详情为空或过大。");
        if(body.Span.StartsWith("\uFEFF"u8))body=body[3..];
        try{
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=28});
            var root=doc.RootElement;
            if(root.GetProperty("code").GetInt32()!=1)throw new InvalidDataException("公开详情未返回成功状态。");
            var info=root.GetProperty("info");
            var id=info.GetProperty("vod_id");
            if(id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)||
               id.ToString()!=target.Work.ToString(CultureInfo.InvariantCulture)||
               info.GetProperty("vod_name").GetString()!=target.Title)
                throw new InvalidDataException("公开详情作品编号或标题不匹配。");
            var labels=(info.GetProperty("vod_play_from").GetString()??"").Split("$$$");
            var blocks=(info.GetProperty("vod_play_url").GetString()??"").Split("$$$");
            if(labels.Length!=blocks.Length||labels.Length>128||labels.Count(x=>x==target.Line)!=1)
                throw new InvalidDataException("公开线路缺失、重复或分组不一致。");
            string? url=null;
            foreach(var entry in blocks[Array.IndexOf(labels,target.Line)].Split('#')){
                int delimiter=entry.IndexOf('$');
                if(delimiter<1||delimiter==entry.Length-1)throw new InvalidDataException("公开分集字段不完整。");
                if(!int.TryParse(entry.AsSpan(0,delimiter),NumberStyles.None,CultureInfo.InvariantCulture,out int n)||
                    n!=target.SiteEpisode)continue;
                if(url!=null)throw new InvalidDataException("公开线路存在重复集号。");
                url=entry[(delimiter+1)..];
            }
            // Check the raw form before Uri can normalize ports, escaped characters or dot segments.
            if(url is not {Length:>0 and <=2048}||url.Contains("..",StringComparison.Ordinal)||
               !Regex.IsMatch(url,@"\Ahttps://akua\.girigirilove\.com/(?:[A-Za-z0-9_~-][A-Za-z0-9_.~-]*/)*[A-Za-z0-9_~-][A-Za-z0-9_.~-]*\.m3u8\z",
                   RegexOptions.CultureInvariant|RegexOptions.NonBacktracking))
                throw new InvalidDataException("未找到唯一、无参数且在允许主机内的公开播放清单。");
            var manifest=new Uri(url,UriKind.Absolute);
            if(manifest.AbsoluteUri!=url)throw new InvalidDataException("播放清单地址不规范。");
            return manifest;
        }catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException){
            throw new InvalidDataException("无法核对公开详情字段或存在重复字段。");
        }
    }
}
