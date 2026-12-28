using System.Diagnostics;
using Xuji.Core;

internal static partial class Program
{
    // Opt-in only. Build a small local H.264 sample without touching an existing
    // programme, an encoder session or any GPU/application settings.
    static async Task CompareDecode(string folder,string encoder,string mode)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=timeout.Token;
        var source=Path.Combine(folder,"two-tracks.mp4");
        await MediaEngine.Run(encoder,["-v","error","-nostdin","-filter_threads","1",
            "-f","lavfi","-i","testsrc2=size=1920x1080:rate=24:duration=12",
            "-f","lavfi","-i","anullsrc=channel_layout=stereo:sample_rate=48000:d=12",
            "-c:v","libx264","-threads:v","2","-crf","26","-preset","veryfast","-pix_fmt","yuv420p",
            "-c:a","aac","-threads:a","1","-movflags","+faststart",source],ct);
        var info=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")).Probe(source,ct);
        if(info.VideoCodec!="h264"||!info.Audio||info.Width!=1920||info.Height!=1080)
            throw new InvalidDataException("测试夹具异常");
        if(mode=="--switch")
        {
            await ExerciseSwitch(source,info,encoder,ct);
            return;
        }
        if(mode=="--encode")
        {
            await CompareEncode(source,info,encoder,ct);
            return;
        }
        foreach(var gpu in new[]{false,true,true,false})
        {
            string[] decoder=gpu?[..NvencPipeline.Device,..NvencPipeline.Decode(info,true)]
                :["-threads:v","2","-protocol_whitelist","file"];
            var timer=Stopwatch.StartNew();
            var progress=await MediaEngine.RunProcess(encoder,["-nostdin","-v","error","-xerror","-err_detect","explode",
                ..decoder,"-i",source,"-map","0:v:0","-map","0:a:0","-f","null","-"],ct,
                EncodeProgress.ForVerification(null,info.Duration));
            timer.Stop();
            if(!progress.Contains("progress=end")||!progress.Split('\n').Any(line=>line.StartsWith("frame=")&&int.TryParse(line[6..].Trim(),out int frames)&&frames==288))
                throw new InvalidDataException("未完成全部 288 帧音视频核验");
            Console.WriteLine($"{(gpu?"NVDEC":"CPU2")}: 288/288, {timer.Elapsed.TotalSeconds:F3} s, {info.Duration / timer.Elapsed.TotalSeconds:F2}x");
        }
    }
}
