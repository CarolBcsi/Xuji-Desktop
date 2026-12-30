using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

// A direct media file (not a playlist) named by a player's address.
public static class DirectMedia {
    const long MaxBytes=16L*1024*1024*1024;
    const int ResumeLimit=2;
    internal static TimeSpan TransferTimeout=>TimeSpan.FromSeconds(15);
    static async Task<HttpResponseMessage> Open(HttpClient client,HttpRequestMessage request,
        IProgress<string>? progress,CancellationToken token){
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TransferTimeout);
        progress?.Report("已取得媒体地址，等待服务器响应（上限 15 秒）。");
        try{return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("直链响应头等待超过 15 秒。");
        }
    }
    internal static bool TooSlow(long elapsed,long bytes,long remaining)=>
        elapsed>=20000&&remaining>8388608&&bytes*1000d/elapsed<262144;
    sealed class RestartDirect():IOException("视频传输不完整。");
    public static Task<string> DownloadAsync(PlayMedia media,string root,string encoder,IProgress<string>? progress,
        CancellationToken token,Action? guard=null,Func<HttpMessageHandler>? transport=null,bool programme=false,Action<string>? verifyDigest=null){
        PlaybackLineBlocklist.Check(media.Page);
        PlaybackLineBlocklist.Check(media.Url);
        if(media.Body!=null){
            if(media.Method is not ("GET" or "POST"))throw new InvalidDataException("播放清单请求方法不支持。");
            HlsDownload.CheckAddress(media.Url);
            return HlsDownload.DownloadCore(media.Url,media.Body,transport?.Invoke()??new SourceNetwork(),root,encoder,progress,token,guard,media.Page,programme,verifyDigest);
        }
        if(media.Method!="GET")throw new InvalidDataException("POST 播放清单缺少已捕获的正文。");
        return DownloadFile(media.Url,root,encoder,progress,token,guard,transport,media.Page,media.RangedMp4Bytes,programme,verifyDigest);
    }
    public static Task<string> DownloadAsync(Uri url,string root,string encoder,IProgress<string>? progress,
        CancellationToken token,Action? guard=null,Func<HttpMessageHandler>? transport=null,Uri? referer=null,bool programme=false)=>
        DownloadFile(url,root,encoder,progress,token,guard,transport,referer,null,programme);
    static async Task<string> DownloadFile(Uri url,string root,string encoder,IProgress<string>? progress,
        CancellationToken token,Action? guard,Func<HttpMessageHandler>? transport,Uri? referer,long? observedBytes,bool programme,Action<string>? verifyDigest=null){
        PlaybackLineBlocklist.Check(referer);
        PlaybackLineBlocklist.Check(url);
        try{return await Once(url,root,encoder,progress,token,guard,transport,referer,observedBytes,programme,verifyDigest).ConfigureAwait(false);}
        catch(IOException e) when(!token.IsCancellationRequested&&
            (e is RestartDirect or HttpIOException||e.InnerException is System.Net.Sockets.SocketException||e.Message.Contains("unexpected EOF",StringComparison.OrdinalIgnoreCase))){
            progress?.Report("直链中断，稍后重新下载一次。");
            await Task.Delay(1500,token).ConfigureAwait(false);
            return await Once(url,root,encoder,progress,token,guard,transport,referer,observedBytes,programme,verifyDigest).ConfigureAwait(false);
        }
    }
    static void CheckResponse(HttpResponseMessage response){
        if((int)response.StatusCode is 401 or 403 or 407 or 412 or 451 or 456||
           response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound)&&
           response.Content.Headers.ContentType?.MediaType is {} type&&type.Equals("text/html",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"媒体拒绝访问或要求验证，HTTP {(int)response.StatusCode}。");
        if(response.StatusCode==HttpStatusCode.TooManyRequests||response.Headers.Contains("Retry-After"))
            throw PlayRateLimitedException.FromHeader((int)response.StatusCode,response.Headers.RetryAfter?.ToString(),DateTimeOffset.UtcNow);
        static bool Duplicate(HttpHeaders headers,string name)=>headers.NonValidated.TryGetValues(name,out var entries)&&entries.Count>1;
        if(Duplicate(response.Headers,"ETag")||Duplicate(response.Content.Headers,"Content-Length")||
           Duplicate(response.Content.Headers,"Content-Range"))
            throw new InvalidDataException("媒体版本或范围声明重复。");
    }
    static long Size(HttpResponseMessage response){
        var headers=response.Content.Headers;
        string type=headers.ContentType?.MediaType??"";
        if(!type.StartsWith("video/",StringComparison.OrdinalIgnoreCase)&&
           !type.Equals("application/octet-stream",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("地址返回的不是视频文件。");
        if(headers.ContentEncoding.Count!=0||response.Headers.TransferEncoding.Count!=0||
           response.StatusCode==HttpStatusCode.OK&&headers.Contains("Content-Range"))
            throw new InvalidDataException("媒体编码或长度范围异常。");
        long length=headers.ContentLength??0;
        if(length is <=0 or >MaxBytes)throw new InvalidDataException("视频长度未知或超过上限。");
        return length;
    }
    static bool Interrupted(IOException ex)=>ex is HttpIOException{HttpRequestError:HttpRequestError.ResponseEnded or HttpRequestError.ConnectionError}||
        ex.InnerException is System.Net.Sockets.SocketException||ex.Message.Contains("unexpected EOF",StringComparison.OrdinalIgnoreCase);

    static async Task Receive(HttpResponseMessage initial,Uri origin,Uri? referer,string temp,Action? guard,
        Func<HttpMessageHandler>? transport,IProgress<string>? progress,CancellationToken token){
        var final=initial.RequestMessage!.RequestUri!;
        long total=Size(initial);
        var tag=initial.Headers.ETag;
        bool resumable=tag is {IsWeak:false}&&tag.Tag!="*"&&initial.Headers.AcceptRanges.Count==1&&
            initial.Headers.AcceptRanges.Single().Equals("bytes",StringComparison.OrdinalIgnoreCase);
        var buffer=new byte[131072];
        long done=0;
        void Check(){
            token.ThrowIfCancellationRequested();
            PlaybackLineBlocklist.Check(referer);
            PlaybackLineBlocklist.Check(origin);
            PlaybackLineBlocklist.Check(final);
            guard?.Invoke();
        }
        await using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
        async Task<bool> Copy(HttpResponseMessage response){
            Check();
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TransferTimeout);
            progress?.Report($"媒体总长 {total/1048576d:F1} MiB，等待首包（上限 15 秒）。");
            Stream opened;
            try{opened=await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException("直链打开数据流超时。");}
            await using var input=opened;
            long start=Environment.TickCount64,checkAt=start+750,reportAt=start,reported=done,measureAt=start,previous=done;
            bool first=true;
            while(true){
                if(Environment.TickCount64>=checkAt){Check();checkAt=Environment.TickCount64+750;}
                int n;
                idle.CancelAfter(TransferTimeout);
                try{n=await input.ReadAsync(buffer,idle.Token).ConfigureAwait(false);}
                catch(OperationCanceledException)when(!token.IsCancellationRequested){
                    throw new TimeoutException(first?"直链首包等待超过 15 秒。":"直链连续 15 秒没有收到数据。");
                }
                catch(IOException e)when(Interrupted(e)&&!token.IsCancellationRequested){return false;}
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if(n==0)return done==total;
                if(n>total-done)throw new InvalidDataException("视频长度超过声明。");
                // Reject a mislabeled challenge page before attempting another request.
                if(done==0&&buffer[0]=='<')throw new InvalidDataException("媒体返回网页，需核对站点验证。");
                if(done<8){
                    for(int i=0;i<n&&done+i<8;i++){
                        int pos=(int)done+i;
                        if(pos>=4&&buffer[i]!="ftyp"u8[pos-4])throw new InvalidDataException("文件不是 MP4。");
                    }
                }
                await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);
                done+=n;
                long now=Environment.TickCount64;
                if(first||now-reportAt>=2000||done==total){
                    string speed=first?"首包已到":$"{(done-reported)*1000d/1048576/Math.Max(1,now-reportAt):F2} MiB/s";
                    progress?.Report($"接收 {done/1048576d:F2} / {total/1048576d:F1} MiB · {done*100d/total:F1}% · {speed}");
                    first=false;reportAt=now;reported=done;
                }
                if(now-measureAt>=20000){
                    if(TooSlow(now-measureAt,done-previous,total-done))
                        throw new TimeoutException("直链连续 20 秒平均速度低于 256 KiB/s，本线路已停止。");
                    measureAt=now;previous=done;
                }
            }
        }
        bool complete=await Copy(initial).ConfigureAwait(false);
        if(!complete&&(!resumable||done==0))throw new RestartDirect();
        // The partial file exists only inside this call. A range goes straight to the
        // previously observed final URL, without cookies, redirect following or auth.
        for(int attempt=1;!complete&&attempt<=ResumeLimit&&done<total;attempt++){
            Check();
            progress?.Report($"直链中断，核对版本后从 {done} 字节续传（{attempt}/{ResumeLimit}）。");
            await Task.Delay(500*attempt,token).ConfigureAwait(false);
            Check();
            HlsDownload.CheckAddress(final);
            using var client=new HttpClient(transport?.Invoke()??(origin.IdnHost==final.IdnHost?
                (HttpMessageHandler)new SourceNetwork():Store.FeedTransport())){Timeout=Timeout.InfiniteTimeSpan};
            using var request=new HttpRequestMessage(HttpMethod.Get,final);
            request.Headers.UserAgent.ParseAdd("Xuji/0.55");
            request.Headers.Referrer=referer;
            request.Headers.Range=new RangeHeaderValue(done,total-1);
            request.Headers.IfRange=new RangeConditionHeaderValue(tag!);
            using var next=await Open(client,request,progress,token).ConfigureAwait(false);
            CheckResponse(next);
            if(next.RequestMessage?.RequestUri?.AbsoluteUri!=final.AbsoluteUri||next.Headers.Contains("Location")||
               next.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK))
                throw new InvalidDataException($"续传地址或响应异常，HTTP {(int)next.StatusCode}。");
            long size=Size(next);
            if(next.StatusCode==HttpStatusCode.OK){
                // If-Range failed or the server ignored Range. Never append a full response.
                progress?.Report("媒体版本变化或服务器不支持续传，放弃旧片段并重新接收完整文件。");
                output.SetLength(0);output.Position=0;done=0;total=size;
                complete=await Copy(next).ConfigureAwait(false);
                break;
            }
            var range=next.Content.Headers.ContentRange;
            if(range==null||!range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||
               range.From!=done||range.To!=total-1||range.Length!=total||size!=total-done||
               !tag!.Equals(next.Headers.ETag))throw new InvalidDataException("续传范围或版本不符，已放弃旧片段。");
            complete=await Copy(next).ConfigureAwait(false);
        }
        Check();
        if(!complete||done!=total)throw new InvalidDataException("视频传输不完整。");
        await output.FlushAsync(token).ConfigureAwait(false);
    }
    static async Task<string> Once(Uri url,string root,string encoder,IProgress<string>? progress,
        CancellationToken token,Action? guard,Func<HttpMessageHandler>? transport,Uri? referer,long? observedBytes,bool programme,Action<string>? verifyDigest=null){
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请配置本机 FFmpeg 和 ffprobe。");
        HlsDownload.CheckAddress(url);
        if(url.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)){
            return await HlsDownload.DownloadCore(url,null,transport?.Invoke()??new SourceNetwork(),root,encoder,progress,token,guard,referer,programme,verifyDigest).ConfigureAwait(false);
        }
        string stamp=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));
        string dir=Path.GetFullPath(Path.Combine(root,"direct",stamp));
        MediaEngine.RejectLinks(dir);
        Directory.CreateDirectory(dir);
        string dest=Path.Combine(dir,"source.mp4"),receipt=Path.Combine(dir,"source.sha256");
        MediaEngine.RejectLinks(dest);MediaEngine.RejectLinks(receipt);
        if(File.Exists(dest)&&File.Exists(receipt)){
            using var existing=File.OpenRead(dest);
            if(observedBytes is long known&&existing.Length!=known)throw new InvalidDataException("播放文件长度已变，未覆盖原片。");
            if(Convert.ToHexString(await SHA256.HashDataAsync(existing,token))==await File.ReadAllTextAsync(receipt,token)){
                if(programme)await ProgrammeQuality.RequireFileAsync(dest,encoder,token).ConfigureAwait(false);
                guard?.Invoke();return dest;
            }
            throw new InvalidDataException("已有同集文件摘要不符，未覆盖。");
        }
        using var client=new HttpClient(new MediaRedirects(transport?.Invoke()??new SourceNetwork(),
            publicProbe:transport!=null,isolated:transport!=null)){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("Xuji/0.55");
        if(referer!=null)request.Headers.Referrer=referer;
        if(observedBytes is long expected){
            if(expected is <=0 or >MaxBytes)throw new InvalidDataException("播放器声明的文件长度无效。");
            request.Headers.Range=new RangeHeaderValue(0,expected-1);
        }
        token.ThrowIfCancellationRequested();
        guard?.Invoke();
        using var response=await Open(client,request,progress,token).ConfigureAwait(false);
        CheckResponse(response);
        if(observedBytes is long advertised&&response.StatusCode==HttpStatusCode.PartialContent){
            var range=response.Content.Headers.ContentRange;
            if(range==null||!range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||range.From!=0||
                range.To!=advertised-1||range.Length!=advertised||Size(response)!=advertised||response.Headers.Contains("Location"))
                throw new InvalidDataException("首个视频响应未覆盖播放器标注的完整范围，未保存。");
        }else if(response.StatusCode!=HttpStatusCode.OK||response.Headers.Contains("Location"))
            throw new InvalidDataException($"媒体返回 HTTP {(int)response.StatusCode}，已停止接收。");
        if(observedBytes!=null&&response.Content.Headers.ContentLength!=observedBytes)
            throw new InvalidDataException("视频长度与播放器记录不同，未保存。");
        var actual=response.RequestMessage!.RequestUri!;
        var type=response.Content.Headers.ContentType?.MediaType??"";
        if(type.Contains("mpegurl",StringComparison.OrdinalIgnoreCase)||actual.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)){
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TransferTimeout);
            try{await response.Content.LoadIntoBufferAsync(4194304,deadline.Token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException("直链返回的播放清单读取超时。");}
            var list=await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            HttpMessageHandler next=actual.IdnHost!=url.IdnHost?Store.FeedTransport():transport?.Invoke()??new SourceNetwork();
            return await HlsDownload.DownloadCore(actual,list,next,root,encoder,progress,token,guard,referer,programme).ConfigureAwait(false);
        }
        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            await Receive(response,url,referer,temp,guard,transport,progress,token).ConfigureAwait(false);
            using(var head=File.OpenRead(temp)){
                var header=new byte[12];
                await head.ReadExactlyAsync(header,token).ConfigureAwait(false);
                if(!header.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidDataException("文件不是 MP4。");
            }
            var info=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")).Probe(temp,token);
            if(programme)ProgrammeQuality.Require(info.Width,info.Height);
            if(!info.Audio||info.Width<320||info.Height<180)throw new InvalidDataException("视频缺少音轨或分辨率过低。");
            string hash;
            using(var pin=File.OpenRead(temp))hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,token));
            verifyDigest?.Invoke(hash);
            guard?.Invoke();
            token.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(receipt,hash,token);
            File.Move(temp,dest,false);
            progress?.Report($"已核验 {info.Width}×{info.Height} · {info.Duration:F3} 秒 · {hash}");
            return dest;
        }finally{File.Delete(temp);}
    }
}
