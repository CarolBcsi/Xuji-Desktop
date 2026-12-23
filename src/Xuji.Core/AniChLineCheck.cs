using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Xuji.Core;

public sealed partial class Store {
    internal static SocketsHttpHandler AniChTransport(){
        // FeedTransport pins the TCP connection to the checked public IPv4
        // results and preserves TLS hostname validation. Never drain large media.
        var handler=FeedTransport();
        handler.MaxResponseDrainSize=0;
        return handler;
    }
}

public static partial class AniChLineCheck {
    const int PlaylistLimit=256*1024;
    const int ProbeSize=1024;

    public static async Task<string> CheckAsync(AniChLine line,CancellationToken token)=>
        await CheckCoreAsync(line,Store.AniChTransport(),token).ConfigureAwait(false);

    internal static async Task<string> CheckCoreAsync(AniChLine line,HttpMessageHandler transport,CancellationToken token){
        using var client=new HttpClient(transport);
        using var db=new Store(RuntimePaths.Database);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct=timeout.Token;
        try{
            ct.ThrowIfCancellationRequested();
            var guard=db.AniChTransferGuard(line,ct);
            async Task<byte[]> Read(Uri address,bool maybePlaylist){
                guard();
                var data=await ProbeRead(client,address,maybePlaylist,ct).ConfigureAwait(false);
                guard();
                return data;
            }
            if(line.Media is not {} uri)return "未通过 · 线路缺少 HTTPS 媒体地址";
            for(int depth=0;depth<2;depth++){
                byte[] data=await Read(uri,true).ConfigureAwait(false);
                if(IsMp4Header(data))return "可读 · 已核对 MP4 文件头";
                string text=new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');
                // Standard master playlists omit ENDLIST. Only accept variants
                // from this branch, never a truncated/live segment list.
                bool master=text.Contains("#EXT-X-STREAM-INF:",StringComparison.Ordinal);
                var list=HlsManifest.Parse(uri,text);
                if(master){
                    if(depth!=0||list.Segments.Length!=0||list.Map!=null||list.Variants.Length==0)
                        return "未通过 · 不支持混合或多层清晰度清单";
                    uri=list.Variants.MaxBy(v=>v.Bandwidth)!.Uri;
                    continue;
                }
                if(list.Segments.Length==0)return "未通过 · 没有媒体分片";
                if(list.Map!=null&&!IsMp4Header(await Read(list.Map,false).ConfigureAwait(false)))
                    return "未通过 · 初始化片段格式异常";
                var first=await Read(list.Segments[0].Uri,false).ConfigureAwait(false);
                bool ts=first.Length>=3*188&&first[0]==0x47&&first[188]==0x47&&first[376]==0x47;
                bool fragment=list.Map!=null&&first.Length>=16&&
                    (first.AsSpan(4,4).SequenceEqual("styp"u8)||first.AsSpan(4,4).SequenceEqual("moof"u8));
                return ts||fragment?"可读 · 已核对 HLS 清单和首段文件头":"未通过 · 首段媒体格式异常";
            }
            return "未通过 · 未找到媒体清单";
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            return "未通过 · 检查超时";
        }catch(HttpRequestException ex){
            if(ex.StatusCode is {} status)return $"未通过 · HTTP {(int)status}";
            return ex.HttpRequestError switch{
                HttpRequestError.NameResolutionError=>"未通过 · 域名解析失败",
                HttpRequestError.SecureConnectionError=>"未通过 · TLS 连接失败",
                HttpRequestError.ConnectionError when ex.ToString().Contains("公开 IPv4")=>"未通过 · 缺少可核验的公网 IPv4",
                HttpRequestError.ConnectionError=>"未通过 · 连接失败",
                _=>"未通过 · 无法安全连接媒体服务"
            };
        }catch(InvalidDataException ex)when(IsPolicyMessage(ex.Message)){
            return "未通过 · "+ex.Message;
        }catch(Exception ex)when(ex is InvalidDataException or IOException or ArgumentException or FormatException){
            return "未通过 · 地址、清单或媒体内容不受支持";
        }
    }

    static bool IsMp4Header(byte[] data)=>data.Length>=16&&data.AsSpan(4,4).SequenceEqual("ftyp"u8);

    static async Task<byte[]> ProbeRead(HttpClient client,Uri uri,bool maybePlaylist,CancellationToken ct){
        HlsDownload.CheckAddress(uri);
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        if(!maybePlaylist||uri.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
            request.Headers.Range=new RangeHeaderValue(0,ProbeSize-1);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK&&
           !(response.StatusCode==HttpStatusCode.PartialContent&&request.Headers.Range!=null&&response.Content.Headers.ContentRange?.From==0))
            throw new HttpRequestException("HTTP",null,response.StatusCode);
        if(response.Headers.Location!=null||response.RequestMessage?.RequestUri is {} final&&final!=uri)
            throw new InvalidDataException();
        await using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] sample=new byte[ProbeSize];
        int count=await stream.ReadAtLeastAsync(sample,ProbeSize,false,ct).ConfigureAwait(false);
        if(count<ProbeSize)return sample[..count];
        if(!maybePlaylist||IsMp4Header(sample))return sample;
        if(!sample.AsSpan().StartsWith("#EXTM3U"u8)&&!sample.AsSpan().StartsWith("\uFEFF#EXTM3U"u8))
            throw new InvalidDataException();
        byte[] full=new byte[PlaylistLimit+1];
        sample.CopyTo(full,0);
        count+=await stream.ReadAtLeastAsync(full.AsMemory(count),full.Length-count,false,ct).ConfigureAwait(false);
        if(count>PlaylistLimit)throw new InvalidDataException();
        return full[..count];
    }
}
