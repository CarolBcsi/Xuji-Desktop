using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Xuji.Core;

/// Signed media URLs are used only for requests. Never persist them or include them in diagnostics.
public static class MediaDurationProbe {
    const int ManifestLimit=4*1024*1024,Window=64*1024;
    const string Verification="媒体地址需要验证或拒绝访问，已停止探测。";

    public static Task<double?> GetAsync(PlayMedia media,CancellationToken token=default,
        Func<HttpMessageHandler>? transport=null)=>ReadAsync(media,token,transport,null);
    internal enum Failure{Timeout,Read,NotFound}
    internal static async Task<double?> ReadAsync(PlayMedia media,CancellationToken token,
        Func<HttpMessageHandler>? transport,Action<Failure>? failed){
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(media);
        PlaybackLineBlocklist.Check(media.Page);
        PlaybackLineBlocklist.Check(media.Url);
        if(media.Method!="GET"&&(media.Method!="POST"||media.Body==null))return null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct=timeout.Token;
        HttpClient? client=null;
        try{
            HlsDownload.CheckAddress(media.Url);
            if(media.Page is {} page)HlsDownload.CheckAddress(page);
            if(media.Url.Fragment!="")return null;
            if(media is {Method:"GET",Body:null,Page:not null,RangedMp4Bytes:>=1048576 and <=17179869184,
                PlayerSeconds:double observedSeconds}&&EpisodeDurationConsensus.Valid(observedSeconds))return observedSeconds;
            async Task<HttpResponseMessage> Read(Uri url,long? start=null,EntityTagHeaderValue? tag=null){
                ct.ThrowIfCancellationRequested();
                client??=new(new MediaRedirects(transport?.Invoke()??Store.FeedTransport(),
                    publicProbe:true,isolated:transport!=null)){Timeout=Timeout.InfiniteTimeSpan};
                using var request=new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.UserAgent.ParseAdd("Xuji/0.55");
                request.Headers.Referrer=media.Page;
                if(start is long pos)request.Headers.Range=new RangeHeaderValue(pos,pos+Window-1);
                if(tag is {IsWeak:false})request.Headers.IfRange=new RangeConditionHeaderValue(tag);
                var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
                try{
                    if(response.StatusCode==HttpStatusCode.TooManyRequests)
                        throw PlayRateLimitedException.FromHeader(429,response.Headers.RetryAfter?.ToString(),DateTimeOffset.UtcNow);
                    if(response.StatusCode==HttpStatusCode.NotFound){
                        if(response.Headers.Contains("Retry-After"))
                            throw PlayRateLimitedException.FromHeader(404,response.Headers.RetryAfter?.ToString(),DateTimeOffset.UtcNow);
                        throw new HttpRequestException("HTTP 404",null,HttpStatusCode.NotFound);
                    }
                    if((int)response.StatusCode is 401 or 403 or 407 or 412 or 451 or 456||
                        response.Content.Headers.ContentType?.MediaType?.Equals("text/html",StringComparison.OrdinalIgnoreCase)==true)
                        throw new InvalidDataException(Verification+$" HTTP {(int)response.StatusCode}。");
                    if(response.Headers.Contains("Retry-After"))
                        throw PlayRateLimitedException.FromHeader((int)response.StatusCode,response.Headers.RetryAfter?.ToString(),DateTimeOffset.UtcNow);
                    if(response.Headers.Location!=null||response.Content.Headers.ContentEncoding.Count!=0)
                        throw new InvalidDataException();
                    return response;
                }catch{response.Dispose();throw;}
            }

            var url=media.Url;
            string? text=media.Body;
            for(int depth=0;depth<2;depth++){
                if(text==null){
                    bool mp4=depth==0&&(media.RangedMp4Bytes!=null||url.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase));
                    using var response=await Read(url,mp4?0:null).ConfigureAwait(false);
                    url=response.RequestMessage!.RequestUri!;
                    if(mp4&&response.StatusCode==HttpStatusCode.PartialContent){
                        var tag=response.Headers.ETag;
                        var total=response.Content.Headers.ContentRange?.Length;
                        if(media.RangedMp4Bytes is long observed&&total!=observed)return null;
                        if(total is not (>0 and <=16L*1024*1024*1024))return null;
                        var head=await Chunk(response,0,total.Value,ct).ConfigureAwait(false);
                        var seconds=Movie(head,0,total.Value,out var next);
                        if(seconds!=null||next<=0)return seconds;
                        // Jump directly past a large mdat atom. Never look for a magic byte string
                        // in compressed movie data or download the intervening bytes.
                        using var tail=await Read(url,next,tag).ConfigureAwait(false);
                        if(tail.StatusCode!=HttpStatusCode.PartialContent||tail.RequestMessage?.RequestUri!=url||
                           tag!=null&&!tag.Equals(tail.Headers.ETag))return null;
                        var bytes=await Chunk(tail,next,total.Value,ct).ConfigureAwait(false);
                        return Movie(bytes,next,total.Value,out _);
                    }
                    if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentRange!=null){
                        if(!response.IsSuccessStatusCode)failed?.Invoke(Failure.Read);
                        return null;
                    }
                    var type=response.Content.Headers.ContentType?.MediaType??"";
                    // A server ignoring the MP4 Range request is not permission to fetch the file.
                    if((mp4||type.StartsWith("video/",StringComparison.OrdinalIgnoreCase))&&
                        !type.Contains("mpegurl",StringComparison.OrdinalIgnoreCase)&&
                        !url.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase))return null;
                    if(response.Content.Headers.ContentLength is 0 or >ManifestLimit)return null;
                    text=await ReadPlaylist(response.Content,ct).ConfigureAwait(false);
                    if(text==null)return null;
                }
                if(text.Length>ManifestLimit)return null;
                text=text.TrimStart('\uFEFF');
                if(text.AsSpan().TrimStart().StartsWith("<",StringComparison.Ordinal))throw new InvalidDataException(Verification);
                var list=HlsManifest.Parse(url,text);
                ct.ThrowIfCancellationRequested();
                if(list.Variants.Length==0)return list.Seconds;
                var best=list.Variants.Any(v=>ProgrammeQuality.MeetsMinimum(v.Width,v.Height))
                    ?list.BestVariant(true).Uri:list.BestVariant(false).Uri;
                if(best==url||best==media.Url)return null;
                url=best;text=null;
            }
            return null;
        }catch(OperationCanceledException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        catch(InvalidDataException e)when(e.Message.StartsWith(Verification,StringComparison.Ordinal)||e.Message==PlaybackLineBlocklist.Rejected){throw;}
        catch(Exception e)when(e is IOException or InvalidDataException or HttpRequestException or TimeoutException or
            OperationCanceledException or FormatException or ArgumentException or OverflowException){
            token.ThrowIfCancellationRequested();
            if(e is HttpRequestException {StatusCode:HttpStatusCode.NotFound})failed?.Invoke(Failure.NotFound);
            else if(e is TimeoutException or OperationCanceledException)failed?.Invoke(Failure.Timeout);
            else if(e is IOException or HttpRequestException)failed?.Invoke(Failure.Read);
            return null;
        }finally{client?.Dispose();}
    }

    static async Task<string?> ReadPlaylist(HttpContent content,CancellationToken ct){
        // A URL without a media suffix may return a movie instead. Inspect only its signature first.
        using var bytes=new MemoryStream();
        await using var stream=await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer=new byte[16384];
        int initial=await stream.ReadAtLeastAsync(buffer.AsMemory(0,10),10,false,ct).ConfigureAwait(false);
        if(initial==0)return null;
        var prefix=Encoding.UTF8.GetString(buffer,0,initial).TrimStart('\uFEFF',' ','\n','\r','\t');
        if(prefix.StartsWith('<'))throw new InvalidDataException(Verification);
        if(!prefix.StartsWith("#EXTM3U",StringComparison.Ordinal))return null;
        bytes.Write(buffer,0,initial);
        while(true){
            int n=await stream.ReadAsync(buffer,ct).ConfigureAwait(false);
            if(n==0)break;
            if(bytes.Length+n>ManifestLimit)return null;
            bytes.Write(buffer,0,n);
        }
        if(content.Headers.ContentLength is long size&&bytes.Length!=size)return null;
        return new UTF8Encoding(false,true).GetString(bytes.GetBuffer(),0,(int)bytes.Length);
    }

    static async Task<byte[]> Chunk(HttpResponseMessage response,long offset,long length,CancellationToken ct){
        var h=response.Content.Headers;
        var range=h.ContentRange;
        long last=Math.Min(offset+Window,length)-1;
        if(range?.Unit!="bytes"||range.From!=offset||range.To!=last||range.Length!=length||
           h.ContentLength is long size&&size!=last-offset+1)throw new InvalidDataException();
        await response.Content.LoadIntoBufferAsync(Window,ct).ConfigureAwait(false);
        var bytes=await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if(bytes.Length!=last-offset+1)throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        return bytes;
    }

    // ISO BMFF sizes include the atom header. Only moov/mvhd declares movie timescale and duration.
    static double? Movie(ReadOnlySpan<byte> data,long offset,long end,out long next){
        next=0;
        bool movie=false;
        for(int i=0;i<256&&data.Length>=8;i++){
            var kind=data.Slice(4,4);
            ulong size=BinaryPrimitives.ReadUInt32BigEndian(data);
            int header=8;
            if(size==1){
                if(data.Length<16)return null;
                size=BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
                header=16;
            }
            if(size<(ulong)header||size>(ulong)(end-offset))return null;
            if(offset==0&&!kind.SequenceEqual("ftyp"u8))return null;
            if(!movie&&kind.SequenceEqual("moov"u8)){
                movie=true;
                end=offset+(long)size;
                size=(ulong)header;
            }else if(movie&&kind.SequenceEqual("mvhd"u8)){
                var body=data[header..];
                if(body.IsEmpty)return null;
                int t=body[0] switch{0=>12,1=>20,_=>-1};
                int required=t==12?20:32;
                if(t<0||body.Length<required||size<(ulong)(header+required))return null;
                uint scale=BinaryPrimitives.ReadUInt32BigEndian(body[t..]);
                ulong duration=t==12?BinaryPrimitives.ReadUInt32BigEndian(body[(t+4)..]):
                    BinaryPrimitives.ReadUInt64BigEndian(body[(t+4)..]);
                if(scale==0||duration==0||duration==(t==12?uint.MaxValue:ulong.MaxValue))return null;
                double seconds=(double)duration/scale;
                return seconds<=21600?seconds:null;
            }
            offset+=(long)size;
            if(size>=(ulong)data.Length){
                if(!movie&&offset+8<=end)next=offset;
                return null;
            }
            data=data[(int)size..];
        }
        return null;
    }
}
