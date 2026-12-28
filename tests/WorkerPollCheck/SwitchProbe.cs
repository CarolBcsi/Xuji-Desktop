using System.Diagnostics;
using Xuji.Core;

internal static partial class Program
{
    // A 12-second clip and a synthetic long-content eligibility window. Only
    // the first GPU input is deliberately rate-limited for this test. This
    // exercises process cancellation and a clean, unrestricted software retry
    // without filling the GPU or waiting for a real machine to be overloaded.
    static async Task ExerciseSwitch(string source,MediaInfo info,string encoder,CancellationToken token)
    {
        var calls=new List<string>();
        var timer=Stopwatch.StartNew();
        double slowAt=0;
        var final=await VerificationDecoder.Run(true,info,900,8,token,null,
            async (gpu,resident,ct,observe)=>{
                calls.Add(gpu?"NVDEC":"CPU2");
                if(!gpu)slowAt=timer.Elapsed.TotalSeconds;
                string[] decode=gpu?["-readrate","1",..NvencPipeline.Device,..NvencPipeline.Decode(info,resident)]:
                    ["-threads:v","2","-protocol_whitelist","file"];
                return await MediaEngine.RunProcess(encoder,["-nostdin","-v","error","-xerror","-err_detect","explode",
                    ..decode,"-i",source,"-map","0:v:0","-map","0:a:0","-f","null","-"],ct,
                    EncodeProgress.ForVerification(null,info.Duration,observe));
            });
        Check(calls.SequenceEqual(["NVDEC","CPU2"]),"节流的硬解进程只切换一次");
        Check(final.TrimEnd().EndsWith("progress=end",StringComparison.Ordinal)&&
            final.Split('\n').Any(line=>line.StartsWith("frame=")&&int.TryParse(line[6..].Trim(),out int frames)&&frames==288)&&
            final.Split('\n').Any(line=>line.StartsWith("out_time_us=")&&long.TryParse(line[12..].Trim(),out long us)&&us>=11900000),
            "软件进程独立回读全部 288 帧及 12 秒的双轨结束回执");
        Console.WriteLine($"Synthetic admission pilot: switch {slowAt:F3}s, software recheck {timer.Elapsed.TotalSeconds-slowAt:F3}s");
    }
}
