using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

/// Public subject artwork for previews and collection covers, separate from video frames.
public static class BangumiCover {
    public static async Task<byte[]> DownloadAsync(int id,CancellationToken token=default){
        if(id<=0)throw new ArgumentOutOfRangeException(nameof(id));
        using var client=new HttpClient(new SocketsHttpHandler{
            UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.All
        }){MaxResponseContentBufferSize=8*1024*1024};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XujiStudio/XujiDesktop (Windows)");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        using var info=await client.GetAsync($"https://api.bgm.tv/v0/subjects/{id}",ct).ConfigureAwait(false);
        info.EnsureSuccessStatusCode();
        using var json=JsonDocument.Parse(await info.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var item=json.RootElement;
        if(item.GetProperty("id").GetInt32()!=id||item.GetProperty("type").GetInt32() is not (2 or 6)||
           !item.TryGetProperty("images",out var images)||images.ValueKind!=JsonValueKind.Object||
           !images.TryGetProperty("large",out var large)||large.GetString() is not string url||
           !Regex.IsMatch(url,$@"\Ahttps://lain\.bgm\.tv/pic/cover/l/[a-f0-9]{{2}}/[a-f0-9]{{2}}/{id}(?:_[A-Za-z0-9]+)?\.jpg\z"))
            throw new InvalidDataException("该作品条目没有可用的大图封面。");
        using var reply=await client.GetAsync(url,ct).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        var data=await reply.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if(reply.Content.Headers.ContentType?.MediaType!="image/jpeg"||data is not [0xff,0xd8,0xff,..])
            throw new InvalidDataException("Bangumi 封面格式异常。");
        return data;
    }
}
