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
    static bool Valid(byte[] b){
        if(b.Length<188*3||b.Length%188!=0)return false;
        for(int n=0;n<b.Length;n+=188)if(b[n]!=71)return false;
        return true;
    }
    static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    static Task Publish(string path,byte[] data,CancellationToken token)=>SegmentTransfer.Publish(path,data,token);
    internal static Task<string> DownloadAsync(PublicVodTarget target,string root,string encoder,
        IProgress<string>? progress,CancellationToken token,Action guard,Uri? resolved=null,DurationVerdict? verdict=null)=>
        DownloadCore(target,root,encoder,progress,token,guard,resolved,verdict,Read);
    internal static async Task<string> DownloadCore(PublicVodTarget target,string root,string encoder,
        IProgress<string>? progress,CancellationToken token,Action guard,Uri? resolved,DurationVerdict? verdict,
        Func<Uri,CancellationToken,Task<byte[]>> read){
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
        var reception=new SegmentTransfer.Reception(checks.Length,8L*1024*1024*1024,progress);
        async ValueTask Transfer(int i,CancellationToken ct){
            string part=At($"{i:D5}.ts"),digest=At($"{i:D5}.sha256");
            byte[] b;
            if(File.Exists(part)&&File.Exists(digest)){
                if(new FileInfo(part).Length>32*1024*1024)throw new InvalidDataException("分片大小异常。");
                b=await File.ReadAllBytesAsync(part,ct);
                if(!Valid(b)||Hash(b)!=await File.ReadAllTextAsync(digest,ct))throw new InvalidDataException($"分片 {i+1} 校验失败。");
            }else{
                lock(sync){
                    if(Environment.TickCount64>=nextCheck){
                        guard();
                        nextCheck=Environment.TickCount64+750;
                    }
                }
                b=await SegmentTransfer.Read(()=>read(list.Segments[i],ct),ct).ConfigureAwait(false);
                if(!Valid(b))throw new InvalidDataException($"分片 {i+1} 非完整 TS。");
                if(File.Exists(part)){
                    if(new FileInfo(part).Length!=b.Length||Hash(await File.ReadAllBytesAsync(part,ct))!=Hash(b))
                        throw new InvalidDataException("中断文件冲突。");
                }else await Publish(part,b,ct);
                await Publish(digest,Encoding.ASCII.GetBytes(Hash(b)),ct);
            }
            checks[i]=Hash(b);
            reception.Received(b.Length);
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
            MaxDegreeOfParallelism=4,CancellationToken=token},Transfer).ConfigureAwait(false);
        string batch=Guid.NewGuid().ToString("N");
        string joined=At(batch+".ts"),mp4=At(batch+".mp4");
        try{
            using(var output=File.Open(joined,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                for(int i=0;i<checks.Length;i++){
                    var part=At($"{i:D5}.ts");
                    var b=await File.ReadAllBytesAsync(part,token);
                    if(Hash(b)!=checks[i])throw new InvalidDataException("拼接前分片内容已变化。");
                    await output.WriteAsync(b,token);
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


