using System.Text;
using Xuji.Core;

internal static partial class Program
{
    static async Task VerificationCheck()
    {
        var media=new MediaInfo(1500,1920,1080,true,"yuv420p"){VideoCodec="h264"};
        Check(VerificationDecoder.Eligible(media,1500,8)&&!VerificationDecoder.Eligible(media,599,8)&&
            !VerificationDecoder.Eligible(media with{Width=3840,Height=2160},1500,8)&&
            !VerificationDecoder.Eligible(media,1500,2)&&!VerificationDecoder.Eligible(media with{VideoCodec="hevc"},1500,8),
            "首段测速只适用于足够长的 1080p 内 H.264 及充足处理器");
        bool Switch(params (double Wall,double Media)[] values)
        {
            var rate=new VerificationDecoder(1500);
            return values.Any(v=>rate.Observe(v.Wall,v.Media));
        }
        Check(Switch((2,7),(4,15),(6,23),(8,33)), "首段三次均低于六倍速可切换");
        Check(!Switch((2,7),(4,15),(6,24)) && !Switch((2,7),(4,15),(6,48),(8,59),(10,66)) &&
            !Switch((2,30),(4,60),(6,90),(8,120)), "少量样本、临时竞争或正常速度不切换");
        Check(!Switch((7,2),(9,8),(11,15),(13,23))&&!Switch((2,140),(4,148),(6,156),(8,164))&&
            !Switch((2,8),(4,7),(6,12),(8,16)), "设备启动迟缓、进度较深、时间戳倒退均不重复核验");
        var attempts=new List<(bool Gpu,bool Resident)>();
        Task<string> Slow(bool gpu,bool resident,CancellationToken ct,Action<double,double>? observer)
        {
            attempts.Add((gpu,resident));
            if (!gpu) return Task.FromResult("full software pass");
            foreach (double second in new[]{2,4,6,8}) observer!(second,second*4);
            ct.ThrowIfCancellationRequested();
            throw new Exception("慢速核验没有被取消");
        }
        var proof=await VerificationDecoder.Run(true,media,1500,8,default,null,Slow);
        Check(proof=="full software pass"&&attempts.SequenceEqual([(true,true),(false,false)]),
            "慢速硬解结果作废，仅接纳从头完成的软件核验");
        int calls=0;
        try
        {
            await VerificationDecoder.Run(true,media,1500,8,default,null,(gpu,resident,ct,observer)=>{
                calls++;
                if(gpu)return Slow(gpu,resident,ct,observer);
                throw new IOException("incomplete CPU verification");
            });
            throw new Exception("误接受损坏素材");
        }
        catch(IOException){Check(calls==2,"软件复核失败不得转回 GPU 或误报成功");}
        using var cancel=new CancellationTokenSource();
        calls=0;
        try
        {
            await VerificationDecoder.Run(true,media,1500,8,cancel.Token,null,(gpu,resident,ct,observe)=>{
                calls++;
                cancel.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult("");
            });
            throw new Exception("未遵守用户停止");
        }
        catch(OperationCanceledException){Check(calls==1,"用户取消不触发解码切换");}
        attempts.Clear();
        proof=await VerificationDecoder.Run(true,media,1500,8,default,null,(gpu,resident,ct,observe)=>{
            attempts.Add((gpu,resident));
            if(resident)throw new IOException("GPU resource transient failure");
            return Task.FromResult("compatibility");
        });
        Check(proof=="compatibility"&&attempts.SequenceEqual([(true,true),(true,false)]),"设备暂时失败维持原有兼容回退");
        int notices=0;
        var text=Encoding.UTF8.GetBytes("frame=24\nout_time_us=1000000\nprogress=continue\nframe=48\nout_time_us=2000000\nprogress=end\n");
        using var input=new StreamReader(new MemoryStream(text));
        var block=await EncodeProgress.ForVerification(null,2,(_,time)=>{if(time==1)notices++;}).ReadAsync(input);
        Check(notices==1&&block.Contains("frame=48")&&block.Contains("progress=end")&&!block.Contains("frame=24"),
            "后台无 UI 时仍可测速并且最后证据块完整");
    }
}
