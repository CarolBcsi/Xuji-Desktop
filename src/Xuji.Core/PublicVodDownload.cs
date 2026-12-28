using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Xuji.Core;

public static class PublicVodDownload {
    static readonly HttpClient Http=new(new SourceNetwork()){
        Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=32*1024*1024};
    static async Task<byte[]> Read(Uri url,CancellationToken token){
        using var req=new HttpRequestMessage(HttpMethod.Get,url);
        req.Headers.UserAgent.ParseAdd("Xuji/0.52");
        using var response=await Http.SendAsync(req,token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri!=url||response.Headers.Location!=null)
            throw new InvalidDataException($"公开媒体返回 HTTP {(int)response.StatusCode}，已停止接收。");
        return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }
    const int PartLimit=32*1024*1024;
    static async Task<HttpResponseMessage> OpenSegment(Uri url,CancellationToken ct){
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("Xuji/0.52");
        var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=url){
            response.Dispose();
            throw new InvalidDataException("媒体地址与清单不符。");
        }
        return response;
    }
    static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    static Task Publish(string path,byte[] data,CancellationToken token)=>SegmentTransfer.Publish(path,data,token);
    internal static Task<string> DownloadAsync(PublicVodTarget target,string root,string encoder,
        IProgress<string>? progress,CancellationToken token,Action guard,Uri? resolved=null,DurationVerdict? verdict=null)=>
        DownloadCore(target,root,encoder,progress,token,guard,resolved,verdict,Read,OpenSegment);
    internal static async Task<string> DownloadCore(PublicVodTarget target,string root,string encoder,
        IProgress<string>? progress,CancellationToken token,Action guard,Uri? resolved,DurationVerdict? verdict,
        Func<Uri,CancellationToken,Task<byte[]>> read,
        Func<Uri,CancellationToken,Task<HttpResponseMessage>>? stream=null){
        token.ThrowIfCancellationRequested();
        PlaybackLineBlocklist.Check(Store.FlowId("girigiri愛動漫"),target.Line);
        if(!Store.CanWatch(EditionTags.Classify(target.Title,target.Line)))
            throw new InvalidDataException("只接收已确认字幕的正片。");
        guard();
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请配置本机 FFmpeg 和 ffprobe。");
        var manifest=resolved??await PublicVodIndex.ResolveAsync(target,token).ConfigureAwait(false);
        guard();
        var bytes=await read(manifest,token).ConfigureAwait(false);
        var list=PublicVodPlaylist.Parse(manifest,new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'));
        if(verdict?.Outlier(list.Seconds)==true)throw new InvalidDataException("清单已变化，时长偏离多数，不下载分片。");
        string stamp=Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(target)+"\n"+manifest.AbsoluteUri+"\n"+Hash(bytes)));
        string dir=Path.GetFullPath(Path.Combine(root,$"bgm-{target.Subject}-E{target.Episode:D3}",stamp));
        MediaEngine.RejectLinks(dir);
        Directory.CreateDirectory(dir);
        string At(string name){var path=Path.Combine(dir,name);MediaEngine.RejectLinks(path);return path;}
        using var lease=File.Open(At("receive.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        string dest=At("source.mp4"), receipt=At("source.sha256");
        if(File.Exists(dest)){
            using var src=File.OpenRead(dest);
            if(File.Exists(receipt)&&Convert.ToHexString(await SHA256.HashDataAsync(src,token))==await File.ReadAllTextAsync(receipt,token)){
                await ProgrammeQuality.RequireFileAsync(dest,encoder,token).ConfigureAwait(false);
                guard();
                return dest;
            }
            throw new InvalidDataException("已有同集文件摘要不符，未覆盖。");
        }
        progress?.Report($"清单 {list.Segments.Length} 片 · {list.Seconds:F1} 秒");
        var sync=new object();
        long nextCheck=0;
        var checks=new string[list.Segments.Length];
        var parallel=SourceNetwork.SegmentParallelism;
        var reception=new SegmentTransfer.Reception(checks.Length,8L*1024*1024*1024,progress);
        async ValueTask Transfer(int i,CancellationToken ct){
            string part=At($"{i:D5}.ts"),digest=At($"{i:D5}.sha256");
            async Task<HttpResponseMessage> Open(CancellationToken cancel){
                var address=list.Segments[i];
                if(stream!=null)return await stream(address,cancel).ConfigureAwait(false);
                return new(HttpStatusCode.OK){Content=new ByteArrayContent(await read(address,cancel).ConfigureAwait(false))};
            }
            if(!File.Exists(part)||!File.Exists(digest)){
                lock(sync){
                    if(Environment.TickCount64>=nextCheck){
                        guard();
                        nextCheck=Environment.TickCount64+750;
                    }
                }
            }
            var received=await SegmentTransfer.Receive(part,digest,PartLimit,SegmentTransfer.Packets.All,Open,ct).ConfigureAwait(false);
            checks[i]=received.Digest;
            reception.Received(received.Size);
        }
        var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
        await Transfer(0,token).ConfigureAwait(false);
        MediaInfo? head=null;
        try{head=await engine.Probe(At("00000.ts"),token).ConfigureAwait(false);}
        catch(Exception e)when(e is IOException or InvalidOperationException or InvalidDataException){
            token.ThrowIfCancellationRequested();
            progress?.Report("首段无法独立读取画幅，封装后复核。");
        }
        if(head is {Width:>0,Height:>0}&&!ProgrammeQuality.MeetsMinimum(head.Width,head.Height)){
            SegmentTransfer.ReleaseParts(At,[checks[0]],hls:false);
            ProgrammeQuality.Require(head.Width,head.Height);
        }
        guard();
        await Parallel.ForEachAsync(Enumerable.Range(1,checks.Length-1),new ParallelOptions{
            MaxDegreeOfParallelism=parallel,CancellationToken=token},Transfer).ConfigureAwait(false);
        string batch=Guid.NewGuid().ToString("N");
        string joined=At(batch+".ts"),mp4=At(batch+".mp4");
        try{
            using(var output=File.Open(joined,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                for(int i=0;i<checks.Length;i++){
                    var part=At($"{i:D5}.ts");
                    var partInfo=await SegmentTransfer.Local(part,output,PartLimit,SegmentTransfer.Packets.All,token).ConfigureAwait(false);
                    if(partInfo.Digest!=checks[i])throw new InvalidDataException("拼接前分片内容已变化。");
                }
            }
            await MediaEngine.Run(encoder,["-nostdin","-v","error","-xerror","-n","-protocol_whitelist","file",
                "-f","mpegts","-i",joined,"-map","0:v:0","-map","0:a:0","-c","copy","-movflags","+faststart",mp4],token).ConfigureAwait(false);
            var info=await engine.Probe(mp4,token).ConfigureAwait(false);
            if(!ProgrammeQuality.MeetsMinimum(info.Width,info.Height)){
                SegmentTransfer.ReleaseParts(At,checks,hls:false);
                ProgrammeQuality.Require(info.Width,info.Height);
            }
            if(!info.Audio||Math.Abs(info.Duration-list.Seconds)>2)
                throw new InvalidDataException("封装后音视频或时长不符。");
            string hash;
            using(var pin=File.OpenRead(mp4))hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,token));
            if(!File.Exists(receipt))await Publish(receipt,Encoding.ASCII.GetBytes(hash),token);
            if(await File.ReadAllTextAsync(receipt,token)!=hash)throw new InvalidDataException("成片摘要冲突。");
            guard();
            File.Move(mp4,dest,false);
            SegmentTransfer.ReleaseParts(At,checks,hls:false);
            progress?.Report($"已核验 {info.Width}×{info.Height} · {info.Duration:F3} 秒 · {hash}");
            return dest;
        }finally{File.Delete(joined);File.Delete(mp4);}
    }
}


