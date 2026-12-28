using System.Diagnostics;
using Xuji.Core;

internal static partial class Program
{
    // Explicit, isolated A/B. Reuse both actual NVENC presets with identical CQ,
    // filters, decoded segments, duration and audio. No output files or tuning.
    static async Task CompareEncode(string file,MediaInfo info,string encoder,CancellationToken ct)
    {
        string Video(int n)=>$"[{n}:v:0]{NvencPipeline.Fit(info,1920,1080,true)},fps=24000/1001,setpts=PTS-STARTPTS[v{n}]";
        var graph=$"{Video(0)};{Video(1)};[0:a:0]{NvencPipeline.Sound}[a0];[1:a:0]{NvencPipeline.Sound}[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
        foreach (var speed in new[]{RenderSpeed.Balanced,RenderSpeed.Fast,RenderSpeed.Fast,RenderSpeed.Balanced})
        {
            var timer=Stopwatch.StartNew();
            var progress=await MediaEngine.RunProcess(encoder,["-nostdin","-v","error","-n",..NvencPipeline.Device,
                ..NvencPipeline.Decode(info,true),"-t","6","-i",file,
                ..NvencPipeline.Decode(info,true),"-ss","6","-t","6","-i",file,
                "-filter_complex",graph,"-map","[v]","-map","[a]",..NvencPipeline.Encode(26,speed),
                "-c:a","aac","-b:a","192k","-f","null","-"],ct,EncodeProgress.ForVerification(null,12));
            timer.Stop();
            string count=progress.Split('\n').FirstOrDefault(x=>x.StartsWith("frame="))?[6..].Trim()??"";
            if(!progress.Contains("progress=end")||!int.TryParse(count,out int frames)||frames is <286 or >290)
                throw new InvalidDataException("未完成全片编码");
            Console.WriteLine($"{speed} CQ26: {frames} frames, {timer.Elapsed.TotalSeconds:F3} s, {12/timer.Elapsed.TotalSeconds:F2}x");
        }
    }
}
