using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    sealed class Log:IProgress<string>{
        internal List<string> Messages {get;}=[];
        public void Report(string message)=>Messages.Add(message);
    }
    sealed class TestClock : TimeProvider {
        long counter;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>counter+=100;
    }
    static int checks;
    static void Check(bool ok,string reason){
        if(!ok)throw new InvalidOperationException(reason);
        Console.WriteLine($"PASS {++checks} {reason}");
    }
    static string Read(EncodeProgress meter,string data){
        using var reader=new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(data)));
        return meter.ReadAsync(reader).GetAwaiter().GetResult();
    }
    [STAThread]
    static int Main(string[] args){
        try{Run(args);return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    static void Run(string[] args){
        if(args.Length!=1||!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请指定 FFmpeg 并使用 E 盘隔离测试目录。");
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-Progress-").FullName;
        var log=new Log();
        Check(EncodeProgress.Create(null,"静默",1)==null&&EncodeProgress.Create(log,"编码",double.NaN)==null,
            "无进度接收方或时长无效时跳过编码进度");
        string first="frame=60\nout_time_us=2500000\nspeed=2.50x\nprogress=continue\n";
        string end="frame=300\nout_time_us=12500000\nspeed=2.50x\nprogress=end\n";
        var raw=Read(EncodeProgress.ForVerification(null,12.5),first+end);
        Check(raw.ReplaceLineEndings("\n")==end,"静默验片保留完整末块并丢弃前块");
        raw=Read(EncodeProgress.ForVerification(log,12.5),first+end);
        Check(raw.ReplaceLineEndings("\n")==end&&log.Messages.Count==2&&log.Messages[0].Contains("20.0%")
            &&log.Messages[0].Contains("本阶段预计还需 00:00:04")&&log.Messages[0].Contains("已用"),"按媒体时间与速度计算本阶段 ETA");
        Check(log.Messages[1].Contains("整片音视频检查")&&log.Messages[1].Contains("核对解码结果")
            &&!log.Messages[1].Contains("封装")&&!log.Messages.Any(s=>s.Contains("100.0%")),"验片不能提前报成功或误报封装");
        Check(!Read(EncodeProgress.ForVerification(null,12.5),first+"frame=299\n").Contains("progress=end"),
            "末块截断不拼接前块的成功字段");
        Check(!Read(EncodeProgress.ForVerification(null,12.5),first+"progress=end\n").Contains("frame="),
            "残缺末块不能借用上一组帧数");
        log.Messages.Clear();
        string body=string.Concat(Enumerable.Repeat(first,24))+end;
        Check(Read(new EncodeProgress(log,"NVENC",12.5,clock:new TestClock()),body)==""&&log.Messages.Count==4&&
            log.Messages[^1].Contains("正在封装")&&log.Messages[^1].Contains(" / 00:00:12"),"连续 24 次更新节流至每秒一次，末块立即显示");
        log.Messages.Clear();
        Read(EncodeProgress.Create(log,"精剪",12.5)!,first.Replace("2.50x","NaN")+end);
        Check(log.Messages.First().Contains("正在估算")&&!log.Messages.First().Contains("NaN"),"没有可靠速度时不捏造剩余秒数");
        var bar=new ProgressBar{Maximum=1,IsIndeterminate=true};
        var status=new TextBlock();
        static void Process()=>Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
        var ui=new RenderStatusProgress(status,bar,()=>true,"测试第 1 集");
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ffmpeg=MediaEngine.RunProcess(args[0],["-nostdin","-v","error","-re","-f","lavfi","-i",
            "color=c=teal:s=160x90:r=24:d=3.6","-f","lavfi","-i","anullsrc=cl=stereo:r=48000:d=3.6",
            "-map","0:v:0","-map","1:a:0","-f","null","-"],cancel.Token,EncodeProgress.ForVerification(ui,3.6));
        string previous="";
        var lines=new List<string>();
        bool determinate=false;
        while(!ffmpeg.IsCompleted){
            Thread.Sleep(15);Process();
            if(previous==status.Text)continue;
            previous=status.Text;lines.Add(previous);Console.WriteLine(previous);
            determinate|=!bar.IsIndeterminate&&bar.Value is >0 and <1;
        }
        string result=ffmpeg.GetAwaiter().GetResult();
        Check(result.Contains("frame=")&&result.Contains("out_time_us=")&&result.TrimEnd().EndsWith("progress=end")&&
            result.Split("progress=").Length==2,"真实 FFmpeg 双轨空输出仅保留可核验末块");
        Check(determinate&&lines.Any(l=>l.Contains("整片音视频检查")&&l.Contains("预计还需"))&&
            lines.Any(l=>l.Contains("已用 00:00:02")),"实际 WPF 验片阶段持续显示已用时间、阶段、进度条和预计剩余时间");
        string elapsed=ui.Finish();
        Check(bar.IsIndeterminate&&elapsed.StartsWith("出片用时 00:00:")&&!elapsed.EndsWith(":00"),"结束释放计时器并恢复上级进度条，保留总耗时");
        status.Text="下一任务";
        ui.Report("迟到的上一任务");Thread.Sleep(550);Process();
        Check(status.Text=="下一任务","结束后过期状态不会覆盖下一任务");
        bool active=true;
        bar.Maximum=100;
        using var cut=new RenderStatusProgress(status,bar,()=>active);
        for(int i=0;i<3000;i++)cut.ReportStage("剪辑 "+i,.37);
        Thread.Sleep(550);Process();
        Check(bar.Value==37&&status.Text.Contains("剪辑 2999"),"100 分制剪辑进度条合并高频更新，仅显示最后一条");
        active=false;status.Text="正在取消";cut.ReportStage("过期进度",.55);Thread.Sleep(550);Process();
        Check(status.Text=="正在取消"&&bar.Value==37,"取消后不覆盖正在停止提示");
        Console.WriteLine($"PASS RenderStatusUiCheck {checks}");
    }
}
