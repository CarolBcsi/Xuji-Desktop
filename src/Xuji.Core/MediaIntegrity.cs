using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed class MediaIntegrityException(string reason,Exception? inner=null)
    : IOException("验片未通过："+reason,inner);

public sealed partial class MediaEngine {
    internal const string DecodeProof="双轨全片解码、画幅与时长通过";
    public const string SampleProof=DecodeProof+"；正片与尾段画面、尾段音频抽样通过（非逐帧认证）";

    static string Seconds(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
    static double Number(string? field)=>double.TryParse(field,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:double.NaN;
    static double Metric(string data,string key){
        var prefix=key+"=";
        var value=data.Split('\n').LastOrDefault(line=>line.StartsWith(prefix,StringComparison.Ordinal))?[prefix.Length..].Trim();
        if(value=="-inf"&&key.EndsWith(".RMS_level",StringComparison.Ordinal))return -100;
        var n=Number(value);
        return double.IsFinite(n)?n:throw new MediaIntegrityException("无法读取解码统计，请检查 FFmpeg 版本。");
    }
    async Task<MediaInfo> VerifyMedia(string path,string source,string? tail,MediaInfo left,MediaInfo? right,
            bool samples,CancellationToken token,bool gpu=false){
        var step="读取成片信息失败";
        try{
            var info=await Probe(path,token);
            if(!info.Audio)throw new MediaIntegrityException("成片缺少音轨。");
            if(info.Width!=left.Width-left.Width%2||info.Height!=left.Height-left.Height%2||!info.DisplayOk)
                throw new MediaIntegrityException("成片画幅、像素比例或旋转方向与配方不符。");
            if(!info.StandardTracks)throw new MediaIntegrityException(info.TrackIssue.Length>0?info.TrackIssue:"成片轨道或容器异常。");
            if(info.PixelFormat!="yuv420p"||info.VideoCodec!="h264"||info.AudioCodec!="aac")
                throw new MediaIntegrityException($"需 8 位 H.264 和 AAC，实际为 {info.VideoCodec}、{info.PixelFormat}、{info.AudioCodec}。");
            var expected=left.Duration+(right?.Duration??0);
            var tolerance=right==null?.10:Math.Clamp(right.Duration*.12,.10,.30);
            bool Complete(double n)=>double.IsFinite(n)&&n>(right==null?0:left.Duration)&&Math.Abs(n-expected)<=tolerance;
            if(!Complete(info.Duration)||!Complete(info.VideoLength))
                throw new MediaIntegrityException(right==null?"分段视频与原片区间时长不符。":"正片加尾段与成片视频时长不符。");
            if(!Complete(info.AudioLength))
                throw new MediaIntegrityException(right==null?"分段音轨与原片区间时长不符。":"音轨时长与正片加尾段不符。");
            step="双轨全片解码失败，可能存在损坏或截断。";
            Task<string> Decode(bool hardware,bool resident,CancellationToken check,Action<double,double>? observe){
                string[] decode=hardware?[..NvencPipeline.Device,..NvencPipeline.Decode(info,resident)]:["-threads:v","2","-protocol_whitelist","file"];
                return RunProcess(ffmpeg,["-nostdin","-v","error","-xerror","-err_detect","explode",..decode,"-i",path,
                    "-map","0:v:0","-map","0:a:0","-f","null","-"],check,EncodeProgress.ForVerification(RenderProgress,expected,observe));
            }
            var progress=await VerificationDecoder.Run(gpu,info,expected,Environment.ProcessorCount,
                token,RenderProgress,Decode).ConfigureAwait(false);
            if(!progress.TrimEnd().EndsWith("progress=end",StringComparison.Ordinal)||Metric(progress,"frame")<1||
               !Complete(Metric(progress,"out_time_us")/1_000_000))
                throw new MediaIntegrityException(step);
            if(samples){
                if(right==null||tail==null)throw new MediaIntegrityException("抽样校验缺少指定片尾。");
                step="无法抽取画面或音频进行比较。";
                await CompareFrame(source,path,0,left.Duration*.5,info,false,token);
                foreach(var part in new[]{.3,.7})await CompareFrame(tail,path,left.Duration,right.Duration*part,info,true,token);
                var start=right.Duration*.35;
                var reference=await AudioStats(tail,start,token);
                var actual=await AudioStats(path,left.Duration+start,token);
                if(Math.Abs(reference.Level-actual.Level)>14||Math.Abs(reference.Crossings-actual.Crossings)>.08)
                    throw new MediaIntegrityException("尾段音频抽样与指定素材不符。");
            }
            return info;
        }catch(MediaIntegrityException){throw;}
        catch(Exception e)when(e is IOException or InvalidDataException or JsonException or KeyNotFoundException or FormatException){
            token.ThrowIfCancellationRequested();
            throw new MediaIntegrityException(step,e);
        }
    }

    // Compare downsampled Y, U and V independently; mean brightness alone misses color swaps.
    async Task CompareFrame(string input,string path,double start,double point,MediaInfo target,bool tail,CancellationToken token){
        var fit=tail?$"scale={target.Width}:{target.Height}:force_original_aspect_ratio=decrease,pad={target.Width}:{target.Height}:(ow-iw)/2:(oh-ih)/2,":"";
        const string down="scale=32:18:flags=area,setsar=1,format=yuv444p,setpts=PTS-STARTPTS";
        var filter=$"[0:v:0]{fit}{down}[ref];[1:v:0]{down}[out];[ref][out]blend=all_mode=difference,signalstats,metadata=mode=print:file=-[diff]";
        var data=await Run(ffmpeg,["-nostdin","-v","error","-xerror","-ss",Seconds(point),"-protocol_whitelist","file","-i",input,
            "-ss",Seconds(start+point),"-protocol_whitelist","file","-i",path,"-filter_complex",filter,"-map","[diff]","-frames:v","1","-f","null","-"],token);
        if(new[]{"Y","U","V"}.Any(x=>Metric(data,"lavfi.signalstats."+x+"AVG")>22))
            throw new MediaIntegrityException((tail?"尾段":"正片")+"画面抽样与指定素材不符。");
    }
    async Task<(double Level,double Crossings)> AudioStats(string input,double point,CancellationToken token){
        var data=await Run(ffmpeg,["-nostdin","-v","error","-xerror","-ss",Seconds(point),"-protocol_whitelist","file","-i",input,
            "-map","0:a:0","-af","aresample=8000,aformat=channel_layouts=mono,atrim=duration=0.2,astats=metadata=1:reset=0,ametadata=mode=print:file=-",
            "-f","null","-"],token);
        var level=Math.Max(-65,Metric(data,"lavfi.astats.1.RMS_level"));
        return (level,level<=-60?0:Metric(data,"lavfi.astats.1.Zero_crossings_rate"));
    }

    internal async Task Inspect(string source,string tail,string output,CancellationToken token=default,bool gpu=false){
        token.ThrowIfCancellationRequested();
        var left=await Probe(source,token);var right=await Probe(tail,token);
        await VerifyMedia(output,source,tail,left,right,true,token,gpu);
    }
}

public sealed partial class Store {
    public async Task<string> InspectRender(RenderJob job,string encoder,CancellationToken token=default){
        using var scope=MediaWorkScope.Link(token);token=scope.Token;
        token.ThrowIfCancellationRequested();
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请在环境与路径指定本机 FFmpeg 和 FFprobe。");
        IntakePath(job.Source);IntakePath(job.Tail);IntakePath(job.Output);
        using var source=File.OpenRead(job.Source);
        using var tail=File.OpenRead(job.Tail);
        using var output=OpenDelivery(job);
        await VerifyRenderReuse(job,token).ConfigureAwait(false);
        var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
        await engine.Inspect(job.Source,job.Tail,job.Output,token,PreferencesForRender(job.Id).Route==RenderRoute.Nvenc).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        ReadHome(()=>{
            if(!RenderJobs().Contains(job))throw new InvalidOperationException("验片期间任务已变化。");
            MatchRecipe(job);
        });
        return MediaEngine.SampleProof;
    }
}
