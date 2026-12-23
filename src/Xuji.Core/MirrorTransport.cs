using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Xuji.Core;

// One offline attachment only. The download reader verifies its final SHA-256;
// the declared digest here identifies the expected object across resumptions.
public sealed class MirrorTransport(Uri attachment,string file,string digest,long bytes):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(attachment is not {IsAbsoluteUri:true}||!FeedMonitor.IsDirectMp4(attachment.OriginalString)||
           request.RequestUri?.OriginalString!=attachment.OriginalString||request.Method.Method!="GET"||request.Content!=null)
            throw new InvalidDataException("离线镜像仅允许读取已指定的 HTTPS MP4 附件。");
        if(bytes is <=0 or >16L*1024*1024*1024||digest is not {Length:64}||!digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("镜像长度或 SHA-256 格式无效。");

        var tag=new EntityTagHeaderValue("\""+digest.ToUpperInvariant()+"\"");
        // A malformed raw Range must never silently become a full response.
        var headers=request.Headers.NonValidated;
        bool partial=headers.TryGetValues("Range",out var ranges);
        bool conditional=headers.TryGetValues("If-Range",out var conditions);
        long offset=0;
        if(partial||conditional){
            if(!partial||!conditional||ranges.Count!=1||conditions.Count!=1||conditions.First()!=tag.Tag)
                throw new InvalidDataException("镜像续传需要唯一且匹配的强 ETag 和 Range。");
            var range=ranges.First();
            if(range.Length<8||!range.StartsWith("bytes=",StringComparison.Ordinal)||!range.EndsWith('-')||
               !long.TryParse(range.AsSpan(6,range.Length-7),NumberStyles.None,CultureInfo.InvariantCulture,out offset)||
               offset>=bytes)
                throw new InvalidDataException("镜像只支持有效的单段 bytes=起点- 续传。");
        }

        var path=ShelfFiles.Sample(Path.GetDirectoryName(file)??"",Path.GetFileName(file));
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{
            ct.ThrowIfCancellationRequested();
            if(stream.Length!=bytes)throw new InvalidDataException("镜像文件长度已变化，请重新核对。");
            stream.Position=offset;
            var response=new HttpResponseMessage(partial?HttpStatusCode.PartialContent:HttpStatusCode.OK){
                RequestMessage=request,Content=new StreamContent(stream)
            };
            response.Headers.ETag=tag;
            response.Headers.AcceptRanges.Add("bytes");
            var h=response.Content.Headers;
            h.ContentType=new MediaTypeHeaderValue("video/mp4");
            h.ContentLength=bytes-offset;
            if(partial)h.ContentRange=new ContentRangeHeaderValue(offset,bytes-1,bytes);
            return Task.FromResult(response);
        }catch{
            stream.Dispose();
            throw;
        }
    }
}
