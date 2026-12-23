using System.Globalization;

namespace Xuji.Core;

public sealed record VideoCoverFrame(double Seconds,byte[] Jpeg){
    public bool HardwareDecoded{get;init;}
}

public static class VideoCoverFrames {
    internal static double Duration(MediaInfo media)=>media.VideoLength>0&&double.IsFinite(media.VideoLength)?
        Math.Min(media.VideoLength,media.Duration):media.Duration;

    // Record the actual trim window while the revision source is still pinned.
    // The queue can then rediscover this boundary after restart or source cleanup.
    internal static async Task<CutResult> RenderRevisionAsync(CutRequest request,string ffmpeg,CancellationToken token=default,
        IProgress<string>? progress=null,string? database=null){
        token.ThrowIfCancellationRequested();
        if(!EnvironmentCheck.Pair(ffmpeg))throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
        request=await AutoTailSettings.ResolveRevisionAsync(request,ffmpeg,token,progress).ConfigureAwait(false);
        string source=NativeReviewMedia.SourceFile(request.Source);
        string probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        MediaEngine.RejectLinks(probe);
        using var pin=File.OpenRead(source);
        var media=await new MediaEngine(ffmpeg,probe).Probe(source,token).ConfigureAwait(false);
        double boundary=Math.Min(Duration(media),request.End??media.Duration)-request.Start;
        if(!double.IsFinite(boundary)||boundary<=0)throw new InvalidDataException("无可核实的正片区间。");
        var result=await CreatorCut.Render(request,ffmpeg,token,progress).ConfigureAwait(false);
        using var db=new Store(database??RuntimePaths.Database);
        db.RecordCoverBoundary(result,boundary);
        return result;
    }

    public static Task<VideoCoverFrame[]> SampleAsync(string ffmpeg,string file,CancellationToken ct=default,
        double? programmeSeconds=null)=>SampleCoreAsync(ffmpeg,file,ct,programmeSeconds,Random.Shared);

    internal static async Task<VideoCoverFrame[]> SampleCoreAsync(string ffmpeg,string file,CancellationToken ct,
        double? programmeSeconds,Random random){
        ct.ThrowIfCancellationRequested();
        if(programmeSeconds is double known&&(!double.IsFinite(known)||known<=0))
            throw new InvalidDataException("正片时长不可用。");
        if(!EnvironmentCheck.Pair(ffmpeg))throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
        string source=ShelfFiles.Sample(Path.GetDirectoryName(file)!,Path.GetFileName(file));
        var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        MediaEngine.RejectLinks(ffmpeg);
        MediaEngine.RejectLinks(probe);
        using var input=File.OpenRead(source);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        var token=timeout.Token;
        var info=await new MediaEngine(ffmpeg,probe).Probe(source,token).ConfigureAwait(false);
        double end=Math.Min(programmeSeconds??info.Duration,Duration(info));
        bool gpu=info.VideoCodec is "h264" or "hevc" or "av1" or "vp9";
        var folder=MediaLibraryPaths.FrameWorkspace();
        var result=new List<VideoCoverFrame>();
        try{
            async Task<bool> TryPoint(double point,string path){
                try{
                    static string Seconds(double value)=>value.ToString("0.000000",CultureInfo.InvariantCulture);
                    async Task Extract(bool hardware){
                        string[] decode=hardware?[..NvencPipeline.Device,..NvencPipeline.Decode(info)]:
                            ["-filter_threads","1","-threads:v","1","-hwaccel","none","-protocol_whitelist","file"];
                        await MediaEngine.Run(ffmpeg,["-nostdin","-n","-v","error",..decode,
                            "-ss",Seconds(point),"-t",Seconds(end-point),"-f","mov","-i",source,
                            "-map","0:V:0","-an","-sn","-frames:v","1","-threads:v","1",
                            "-vf","trim=end="+Seconds(end-point)+",scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720,setsar=1",
                            "-pix_fmt","yuvj420p","-q:v","3","-update","1",path],token).ConfigureAwait(false);
                    }
                    try{await Extract(gpu).ConfigureAwait(false);}
                    catch(IOException)when(gpu&&!token.IsCancellationRequested){
                        gpu=false;
                        File.Delete(path);
                        await Extract(false).ConfigureAwait(false);
                    }
                    if(!File.Exists(path)||new FileInfo(path).Length is <1024 or >2000000)return false;
                    var jpeg=await File.ReadAllBytesAsync(path,token).ConfigureAwait(false);
                    if(result.Any(f=>f.Jpeg.AsSpan().SequenceEqual(jpeg)))return false;
                    result.Add(new(point,jpeg){HardwareDecoded=gpu});
                    return true;
                }finally{File.Delete(path);}
            }
            // Unknown legacy files retain the earlier conservative distribution.
            double step=programmeSeconds.HasValue?.135:.095;
            for(int i=0;i<6;i++){
                string path=Path.Combine(folder.FullName,$"{i}.jpg");
                double point=end*(.07+(i+random.NextDouble())*step);
                // Adjacent seeks can decode the same frame. Retry once at this
                // slot's centre without widening the range or duplicating stills.
                double centre=end*(.07+(i+.5)*step);
                if(!await TryPoint(point,path).ConfigureAwait(false)&&point!=centre)
                    await TryPoint(centre,path).ConfigureAwait(false);
            }
        }finally{folder.Delete();}
        if(result.Count==0)throw new InvalidDataException("未取得可用静帧。");
        // At fixed dimensions and quality a flat or black frame compresses to few bytes.
        return result.OrderByDescending(frame=>frame.Jpeg.Length).ToArray();
    }
}

public sealed partial class Store {
    internal void RecordCoverBoundary(CutResult result,double seconds)=>Atomic(()=>{
        Exec("""
            CREATE TABLE IF NOT EXISTS video_cover_boundaries(
                output TEXT NOT NULL,digest TEXT NOT NULL,seconds REAL NOT NULL,
                PRIMARY KEY(output,digest))
            """);
        Exec("INSERT OR REPLACE INTO video_cover_boundaries VALUES($0,$1,$2)",result.Output,result.Sha256,seconds);
        return true;
    });

    internal async Task<double?> CoverProgrammeAsync(string ffmpeg,string file,string digest,CancellationToken ct,string? localSource=null){
        ct.ThrowIfCancellationRequested();
        if(digest.Length!=64||!digest.All(char.IsAsciiHexDigit))return null;
        if(MigrationTable("video_cover_boundaries")){
            using var q=Cmd("SELECT seconds FROM video_cover_boundaries WHERE output=$0 AND digest=$1",file,digest);
            if(q.ExecuteScalar() is double span&&span>0&&double.IsFinite(span))return span;
        }
        try{
            // A local cut can outlive the database that cached its programme boundary.
            if(localSource!=null&&LocalEpisodeRender.Read(localSource,file) is {} receipt&&receipt.OutputHash==digest){
                using var raw=File.OpenRead(localSource);
                var programme=await LocalProgrammeQuality.ProbeAsync(localSource,ffmpeg,ct,true).ConfigureAwait(false);
                if(LocalEpisodeRender.Read(localSource,file)!=receipt)return null;
                var seconds=VideoCoverFrames.Duration(programme);
                return seconds<=receipt.Media.Duration?seconds:null;
            }
            if(!MigrationTable("render_completion"))return null;
            var jobs=RenderJobs().Where(x=>x.Output==file&&x.State=="completed").ToArray();
            if(jobs is not [var job]||EvidenceFor(job).OutputHash!=digest)return null;
            var recipe=PreferencesForRender(job.Id).Timeline;
            using(var q=Cmd("SELECT stamp FROM render_completion WHERE job=$0 AND version=$1",job.Id,recipe.Version()))
                if(q.ExecuteScalar() is not string stamp||stamp!=CompletionStamp(job))return null;
            string probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
            MediaEngine.RejectLinks(probe);
            string source=ShelfFiles.Sample(Path.GetDirectoryName(job.Source)!,Path.GetFileName(job.Source));
            using var pin=File.OpenRead(source);
            if(await MirrorHash(pin,ct).ConfigureAwait(false)!=job.SourceHash)return null;
            return VideoCoverFrames.Duration(await new MediaEngine(ffmpeg,probe).Probe(source,ct).ConfigureAwait(false));
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException){
            return null;
        }
    }
}
