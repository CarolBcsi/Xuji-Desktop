using System.Globalization;
using System.Security.Cryptography;

namespace Xuji.Core;

public sealed record CutRequest(string Source,string Tail,string Output,double Start,double? End,int Crf){
    public RenderRoute Route {get;init;}=RenderRoute.Nvenc;
    public RenderSpeed Speed {get;init;}=RenderSpeed.Balanced;
    public bool AutoQuality {get;init;}
    internal NativeReview? Revision {get;init;}
    internal string? TailDigest {get;init;}
    internal Action? BeforeRevisionSave {get;init;}
}
public sealed record CutResult(string Output,string Sha256,MediaInfo Media){
    internal string? Source {get;init;}
    internal int SourceWidth {get;init;}
    internal int SourceHeight {get;init;}
}

// Explicit one-off edit only: no worker, account, queue or publication permissions.
public static class CreatorCut {
    static string Local(string file){
        if(!Path.IsPathFullyQualified(file))throw new InvalidDataException("请选择本机 MP4 文件。");
        return ShelfFiles.Sample(Path.GetDirectoryName(file)!,Path.GetFileName(file));
    }
    static string Seconds(double seconds)=>seconds.ToString("0.######",CultureInfo.InvariantCulture);

    public static async Task<CutResult> Render(CutRequest request,string ffmpeg,
        CancellationToken token=default,IProgress<string>? progress=null){
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if(!EnvironmentCheck.Pair(ffmpeg))throw new InvalidDataException("请选择同目录具备 ffprobe 的 FFmpeg。");
        if(request.Route is not (RenderRoute.Nvenc or RenderRoute.Standard))throw new InvalidDataException("精剪不支持该处理方式。");
        var gpu=request.Route==RenderRoute.Nvenc;
        if(!Enum.IsDefined(request.Speed))throw new InvalidDataException("未知显卡编码速度。");
        if(request.Revision!=null&&!gpu)throw new InvalidDataException("受管修订需要 NVIDIA NVENC。");
        if(request.Crf is <1 or >51)throw new InvalidDataException("编码质量值应在 1 至 51 之间。");
        if(!double.IsFinite(request.Start)||request.Start<0||
            request.End is {} stop&&(!double.IsFinite(stop)||stop<=request.Start))
            throw new InvalidDataException("请核对起止秒数，结束时间必须晚于起点。");
        request=await AutoTailSettings.ResolveRevisionAsync(request,ffmpeg,token,progress).ConfigureAwait(false);
        var source=request.Revision==null?Local(request.Source):NativeReviewMedia.SourceFile(request.Source);
        var tail=string.IsNullOrEmpty(request.Tail)?null:Local(request.Tail);
        if(source.Equals(tail,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请另选尾段，不能重复使用正片。");
        var output=Local(request.Output);
        void Validate(){
            if(request.Revision is {} row)NativeReviewMedia.ValidateOutput(row,source,tail,Local(output));
            else MediaEngine.ValidateOutput(source,tail??source,Local(output));
        }
        Validate();
        var folder=Path.GetDirectoryName(output)!;
        var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        MediaEngine.RejectLinks(ffmpeg);
        MediaEngine.RejectLinks(probe);
        var engine=new MediaEngine(ffmpeg,probe);
        progress?.Report("读取正片与音轨信息…");
        using var original=File.OpenRead(source);
        using var ending=tail==null?null:File.OpenRead(tail);
        if(request.TailDigest!=null&&(ending==null||
            Convert.ToHexString(await SHA256.HashDataAsync(ending,token).ConfigureAwait(false))!=request.TailDigest))
            throw new InvalidDataException("修订片尾指纹已变化，未生成成片。");
        var left=await engine.Probe(source,token).ConfigureAwait(false);
        ProgrammeQuality.Require(left.Width,left.Height);
        var right=tail==null?null:await engine.Probe(tail,token).ConfigureAwait(false);
        if(!left.Audio||right is {Audio:false})
            throw new InvalidDataException(!left.Audio?"正片缺少音轨，未出片。":"尾段缺少音轨，未拼接。");
        double end=request.End??left.Duration;
        if(end>left.Duration||end-request.Start<0.1)
            throw new InvalidDataException($"截取范围须在正片 {Seconds(left.Duration)} 秒内，且至少 0.1 秒。");
        double length=end-request.Start;
        int width=left.Width&~1,height=left.Height&~1;
        if(width<2||height<2)throw new InvalidDataException("正片画幅异常。");
        static string? Rate(string value){
            var fps=value.Split('/');
            return fps.Length==2&&int.TryParse(fps[0],out var a)&&int.TryParse(fps[1],out var b)&&
                a<=1_000_000&&b>0&&a/(double)b is >=10 and <=120?FormattableString.Invariant($"{a}/{b}"):null;
        }
        // HLS concatenation can produce a huge average-rate fraction, which
        // cannot be represented in the MP4 time base or the encoder.
        string rate=Rate(left.FrameRate)??Rate(left.NominalFrameRate)??"30";
        string Segment(int index,double duration,string v,string s,bool resident){
            var t=Seconds(duration);
            var size=gpu?NvencPipeline.Fit(index==0?left:right!,width,height,resident):
                $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,"+
                $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p";
            return $"[{index}:v:0]trim=duration={t},setpts=PTS-STARTPTS,"+
                $"{size},fps={rate}[{v}];"+
                $"[{index}:a:0]atrim=duration={t},asetpts=PTS-STARTPTS,aresample=48000:async=1:min_hard_comp=0.02:first_pts=0,aformat=channel_layouts=stereo[{s}]";
        }
        string Graph(bool resident)=>right==null?Segment(0,length,"v","a",resident):
            Segment(0,length,"v0","a0",resident)+";"+Segment(1,right.Duration,"v1","a1",resident)+
            ";[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
        string temp=ShelfFiles.Sample(folder,"xuji-cut-"+Guid.NewGuid().ToString("N")+".mp4");
        if(File.Exists(temp))throw new IOException("临时文件名冲突，请重试。");
        string[] device=gpu?NvencPipeline.Device:["-filter_complex_threads","2"];
        int cq=gpu&&request.AutoQuality?RenderRoutes.AutomaticCq(left,right):request.Crf;
        string[] encode=gpu?NvencPipeline.Encode(cq,request.Speed):["-c:v","libx264","-threads:v","2","-preset","fast",
            "-crf",request.Crf.ToString(CultureInfo.InvariantCulture),"-pix_fmt","yuv420p"];
        string[] Arguments(bool resident){
            string[] Decode(MediaInfo input)=>gpu?NvencPipeline.Decode(input,resident):
                ["-threads:v","2","-reinit_filter:v","0","-protocol_whitelist","file"];
            string[] endingInput=right==null?[]:[..Decode(right),"-f","mov","-i",tail!];
            return ["-nostdin","-v","error","-xerror","-n",..device,
                ..Decode(left),"-ss",Seconds(request.Start),"-t",Seconds(length),"-f",
                source.EndsWith(".mkv",StringComparison.OrdinalIgnoreCase)?"matroska":"mov","-i",source,
                ..endingInput,
                "-filter_complex",Graph(resident),"-map","[v]","-map","[a]","-map_metadata","-1","-map_chapters","-1",
                ..encode,"-c:a","aac","-b:a","192k","-movflags","+faststart",temp];
        }
        bool moved=false;
        try{
            progress?.Report((gpu?$"NVIDIA NVENC · CQ {cq}":"CPU · x264")+(right==null?" 正在精剪…":" 正在精剪并拼接尾段…"));
            var meter=EncodeProgress.Create(progress,gpu?$"NVENC 精剪 CQ {cq} · {request.Speed.Label()}":"CPU 精剪",length+(right?.Duration??0));
            if(gpu)await NvencPipeline.RenderAsync(ffmpeg,temp,Arguments,NvencPipeline.CanStayOnGpu(left,width,height)&&
                (right==null||NvencPipeline.CanStayOnGpu(right,width,height)),token,meter,progress).ConfigureAwait(false);
            else await MediaEngine.RunProcess(ffmpeg,Arguments(false),token,meter).ConfigureAwait(false);
            progress?.Report("正在复核成片画幅、音轨、时长及摘要…");
            using var pin=new FileStream(Local(temp),FileMode.Open,FileAccess.Read,
                FileShare.Read|FileShare.Delete,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
            var media=await engine.Probe(temp,token).ConfigureAwait(false);
            ProgrammeQuality.Require(media.Width,media.Height);
            double expected=length+(right?.Duration??0);
            bool Complete(double n)=>double.IsFinite(n)&&n>0&&Math.Abs(n-expected)<=0.25&&
                (right==null||n>length);
            if(!media.StandardTracks||!media.DisplayOk||!media.Audio||media.VideoCodec!="h264"||
               media.AudioCodec!="aac"||media.Width!=width||media.Height!=height||
               !Complete(media.VideoLength)||!Complete(media.AudioLength)||!Complete(media.Duration))
                throw new MediaIntegrityException("精剪成片画幅、音轨或时长与选择不符，未保存。");
            var digest=Convert.ToHexString(await SHA256.HashDataAsync(pin,token).ConfigureAwait(false));
            if(request.Revision!=null)request.BeforeRevisionSave?.Invoke();
            Validate();
            token.ThrowIfCancellationRequested();
            File.Move(temp,output,false);
            moved=true;
            return new(output,digest,media){Source=source,SourceWidth=left.Width,SourceHeight=left.Height};
        }finally{
            if(!moved&&File.Exists(temp))File.Delete(Local(temp));
        }
    }
}
