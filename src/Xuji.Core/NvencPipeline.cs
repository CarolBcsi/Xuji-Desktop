using System.Globalization;

namespace Xuji.Core;

public sealed class GpuRenderException(string message,Exception inner) : IOException(message,inner);

// Decode both videos on NVDEC, normalize the frame clock, encode with NVENC.
// Keep compatible frames on the card. A mid-stream SPS change may recreate
// the CUDA pool, so a stable NV12 transfer path remains available.
internal static class NvencPipeline {
    internal const string Recipe="NVIDIA NVENC 硬编";
    internal const string CopyRecipe="快速拼接（正片流拷贝）";
    internal const string Sound="aresample=48000:async=1:min_hard_comp=0.02:first_pts=0,aformat=channel_layouts=stereo,asetpts=PTS-STARTPTS";
    internal static string[] Device=>["-init_hw_device","cuda=gpu:0","-filter_hw_device","gpu",
        "-filter_threads","2","-filter_complex_threads","2"];
    // Use one host-side decoder submission thread per input. The inputs keep
    // separate NVDEC surfaces while the hardware processes frames in parallel.
    internal static bool CanStayOnGpu(MediaInfo input,int width,int height)=>
        input.Width==width&&input.Height==height&&input.PixelFormat=="yuv420p"&&input.DisplayOk;
    internal static string[] Decode(MediaInfo input,bool resident=false)=>["-threads:v","1","-hwaccel","cuda","-hwaccel_device","gpu",
        "-hwaccel_output_format",resident?"cuda":input.PixelFormat is "yuv420p10le" or "p010le"?"p010le":"nv12",
        "-extra_hw_frames","10","-reinit_filter:v","0","-protocol_whitelist","file"];
    internal static string[] Encode(int cq,RenderSpeed speed=RenderSpeed.Balanced){
        if(cq is <1 or >51)throw new InvalidDataException("显卡编码质量 CQ 必须在 1 到 51 之间。");
        var (preset,pass,lookahead)=speed switch{
            RenderSpeed.Fast=>("p3","disabled","0"),
            RenderSpeed.Balanced=>("p4","disabled","8"),
            RenderSpeed.Quality=>("p5","qres","16"),
            _=>throw new InvalidDataException("未知显卡速度档位。")
        };
        return ["-c:v","h264_nvenc","-preset",preset,"-tune","hq","-rc","vbr","-cq",cq.ToString(CultureInfo.InvariantCulture),
            "-b:v","0","-multipass",pass,"-spatial-aq","1","-temporal-aq","1","-rc-lookahead",lookahead,
            "-bf","3","-profile:v","high"];
    }
    internal static string Fit(MediaInfo input,int width,int height,bool resident=false){
        if(resident){
            if(!CanStayOnGpu(input,width,height))throw new InvalidDataException("显存内拼接需要匹配的 8 位画幅。");
            return "setsar=1";
        }
        var tenBit=input.PixelFormat is "yuv420p10le" or "p010le";
        if(!tenBit&&input.Width==width&&input.Height==height)return "format=nv12,setsar=1";
        var pad=(long)input.Width*height!=(long)input.Height*width;
        var fit=pad?":force_original_aspect_ratio=decrease:force_divisible_by=2":"";
        // pad_cuda may hand through an unpadded frame in the source pool. A
        // dedicated output pool makes hwdownload reliable even on rounding.
        var border=pad?$",pad_cuda={width}:{height}:(ow-iw)/2:(oh-ih)/2,scale_cuda={width}:{height}:format=nv12:passthrough=0":"";
        return $"format={(tenBit?"p010le":"nv12")},hwupload,scale_cuda={width}:{height}:format=nv12:passthrough=0{fit}{border},hwdownload,format=nv12,setsar=1";
    }
    internal static bool RetryTransfer(IOException ex){
        var error=ex.InnerException?.Message??ex.Message;
        return !new[]{"No space left","Permission denied","Unknown encoder","Encoder not found",
            "No such file","invalid data found","nvcuda.dll","driver version"}.Any(
                text=>error.Contains(text,StringComparison.OrdinalIgnoreCase));
    }
    internal static async Task RenderAsync(string ffmpeg,string path,Func<bool,string[]> args,bool resident,
            CancellationToken ct,EncodeProgress? meter,IProgress<string>? progress){
        if(File.Exists(path))throw new IOException("临时文件已存在。");
        try{await Run(ffmpeg,args(resident),ct,meter).ConfigureAwait(false);}
        catch(GpuRenderException e)when(resident&&RetryTransfer(e)){
            ct.ThrowIfCancellationRequested();
            progress?.Report("显存直连未完成，正在使用兼容模式重试显卡编码…");
            MediaEngine.RejectLinks(path);
            File.Delete(path);
            await Run(ffmpeg,args(false),ct,meter).ConfigureAwait(false);
        }
    }
    // Reserve at the leaf only. Tail composition, retries and each part call
    // this separately. Never hold a seat while awaiting another encoder.
    // Existence, not thread-affine ownership, is the lease. The OS reclaims
    // the handle on process exit. A failed contender immediately closes its copy.
    internal static async Task<IDisposable> EncoderSeatAsync(CancellationToken ct){
        var prefix=RuntimePaths.Pipe(RuntimePaths.Database)+"-nvenc-";
        while(true){
            ct.ThrowIfCancellationRequested();
            for(int i=0;i<2;i++){
                var handle=new Mutex(false,prefix+i,out var created);
                if(created)return handle;
                handle.Dispose();
            }
            await Task.Delay(200,ct).ConfigureAwait(false);
        }
    }
    internal static async Task Run(string ffmpeg,string[] args,CancellationToken ct,EncodeProgress? progress=null){
        using var fence=MediaWorkScope.Link(ct);
        ct=fence.Token;
        using var seat=await EncoderSeatAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        progress?.StartEncoder();
        try{await MediaEngine.RunProcess(ffmpeg,args,ct,progress).ConfigureAwait(false);}
        catch(IOException ex){
            ct.ThrowIfCancellationRequested();
            var error=ex.Message;
            bool Has(string s)=>error.Contains(s,StringComparison.OrdinalIgnoreCase);
            var reason=Has("No space left")?"目标磁盘空间不足":
                Has("Permission denied")?"无法写入目标目录":
                Has("No such filter")?"FFmpeg 缺少 CUDA 缩放或补边滤镜":
                Has("Unknown encoder")||Has("Encoder not found")?"FFmpeg 缺少 h264_nvenc 编码器":
                Has("out of memory")||Has("resource unavailable")?"显存不足或显卡繁忙":
                Has("driver")||Has("device")||Has("nvcuda")?"请检查 NVIDIA 显卡驱动和可用设备":
                Has("width")||Has("height")?"请核对显卡支持的画幅和输入尺寸":"请检查素材格式、显卡状态和 FFmpeg 硬件支持";
            throw new GpuRenderException("NVIDIA 显卡处理失败，"+reason+"。未切换到 CPU 编码。",ex);
        }
    }
}
