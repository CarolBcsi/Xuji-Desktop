using System.Diagnostics;
using Xuji.Core;

internal static partial class Program
{
    const int W = 960, H = 540;
    static readonly string FFmpeg = Environment.GetEnvironmentVariable("XUJI_TEST_FFMPEG") ?? "ffmpeg";
    static readonly string FFprobe = Environment.GetEnvironmentVariable("XUJI_TEST_FFPROBE") ?? "ffprobe";
    static string Draw(string text, string xy = "(w-tw)/2:y=(h-th)/2", int size = 38) =>
        $"drawtext=fontfile='{Environment.GetFolderPath(Environment.SpecialFolder.Fonts).Replace('\\','/').Replace(":",@"\:")}/msyh.ttc':" +
        $"text='{text}':fontsize={size}:x={xy}:fontcolor=white:bordercolor=black:borderw=2";

    static int total;
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        total++;
        Console.WriteLine($"PASS {total} {message}");
    }
    static async Task<(string File, MediaInfo Info)> Make(string dir, string name, int seconds, string filters,
        string source = "color=0x204060", int width = 960, int height = 540, int fps = 5)
    {
        var path = Path.Combine(dir, name + ".mp4");
        var input = $"{source}:size={width}x{height}:r={fps}:d={seconds}";
        await MediaEngine.Run(FFmpeg, ["-v","error","-f","lavfi","-i",input,"-vf",filters,"-c:v","libx264",
            "-threads","2","-pix_fmt","yuv420p","-crf","18","-preset","ultrafast",path]);
        return (path, await new MediaEngine(FFmpeg, FFprobe).Probe(path));
    }
    static async Task<ProgrammeAdReport> Scan((string File, MediaInfo Info) m, string? hash = null)
    {
        var result = await ProgrammeAd.ScanAsync(m.File, FFmpeg, m.Info, default, hash);
        Console.WriteLine($"Fixture {Path.GetFileName(m.File)} · {result.State} · {result.Reason} · {result.Samples} 帧 · {result.Caption} · {result.Elapsed} · " +
            string.Join(" ", result.Hits.Select(h=>$"{h.Seconds}/{h.Kind}")));
        return result;
    }
    static async Task Main(string[] args)
    {
        if (args is ["--rules-only"])
        {
            CueChecks();
            Console.WriteLine($"TOTAL {total} checks passed");
            return;
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Require(ProgrammeAd.RestartOnCpu(480,9,6500,4850,8),"长片前段持续等显卡解码才切换 CPU");
        Require(!ProgrammeAd.RestartOnCpu(480,9,6500,980,8)&&!ProgrammeAd.RestartOnCpu(480,20,6500,4100,8),
            "识别耗时或解码正常时不中断");
        Require(!ProgrammeAd.RestartOnCpu(480,50,9000,7700,8)&&!ProgrammeAd.RestartOnCpu(480,9,6500,4850,2)&&
            !ProgrammeAd.RestartOnCpu(90,7,6500,4850,8),"进度较深、核心不足和短片不重扫");
        var dir = Path.Combine(Path.GetTempPath(), "Xuji-ProgrammeAd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        RuntimePaths.TestDirectory = dir;
        try
        {
            if (args is ["--probe", var path])
            {
                var media = await new MediaEngine(FFmpeg, FFprobe).Probe(path);
                int failures = 0;
                AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
                {
                    if (Interlocked.Increment(ref failures)>15) return;
                    var ex = e.Exception;
                    Console.WriteLine($"Diagnostic {ex.GetType().Name} {ex.HResult:X} {ex.TargetSite?.DeclaringType?.Name} {ex.TargetSite?.Name}");
                };
                var report = await ProgrammeAd.ScanAsync(path, FFmpeg, media, default,
                    progress:new Progress<string>(p => Console.WriteLine(p)));
                Console.WriteLine($"Probe {report.State} / {report.Reason} / {report.Samples} / {report.Elapsed} / {report.Caption}");
                Environment.ExitCode = report.State == ProgrammeAdState.Unknown ? 1 : 0;
                return;
            }
            const string overlay = "澳门新葡京  注册送彩金";
            CueChecks();
            foreach(var (name,text) in new[]{("scan","字幕组  扫码下载"),("reward","压制  注册福利"),("ordinary","星空字幕组  压制  小明"),
                ("site","稀饭 NEXT 官方网站 WWW.TEST.INVALID"),("source","番薯动漫 官方网址 WWW.TEST.INVALID"),
                ("download","稀饭 NEXT 官方网站 WWW.TEST.INVALID 扫码下载"),("gift","番薯动漫 官方网址 WWW.TEST.INVALID 注册福利")}){
                var sample=await Make(dir,name,18,Draw(text,"22:y=22",34));
                var ad=await Scan(sample);
                Require(name is "ordinary" or "site" or "source"?ad.State==ProgrammeAdState.NoEvidence:
                    ad.State==ProgrammeAdState.Detected&&ad.ConfirmedHit!=null,"本机 OCR 区分署名和推广 "+text);
            }
            var boundaries = await Make(dir, "head-middle-tail", 48,
                Draw(overlay) + ":enable='lt(t,7)+between(t,19,26)+gte(t,41)'");
            var timeline = await Scan(boundaries);
            Require(timeline.State == ProgrammeAdState.Detected && timeline.Hits.Length == 3 &&
                timeline.Hits[0].Seconds == 0 && timeline.Hits[1].Seconds is >=19 and <=26 &&
                timeline.Hits[2].Seconds is >=41 and <48,
                "同一视频从起始帧、片中到结束前 7 秒均留有独立广告命中时间");
            Require(ProgrammeAd.Classify(ProgrammeAd.Simplify("澳門新葡京  註冊送彩金")).Level == ProgrammeAd.Confidence.Clear,
                "繁体推广文案归一");
            string[] positions = ["22:y=22", "w-tw-22:y=22", "22:y=h-th-22", "w-tw-22:y=h-th-22", "(w-tw)/2:y=(h-th)/2"];
            var watermarks = await Make(dir,"zones",68, string.Join(",", positions.Select((xy,i) =>
                Draw(overlay, xy, 29) + $":enable='between(t,{i * 13 + 3}.2,{i * 13 + 10}.2)'")));
            var result = await Scan(watermarks);
            Require(result.State == ProgrammeAdState.Detected && result.Samples >= 22, "对全片按时间抽帧");
            Require(result.Hits.Length == 5 && result.Hits.All(h=>h.Kind=="片中短时推广"), "识别四角和居中 7 秒插播");
            var cut = await Make(dir, "clip", 48, Draw(overlay, size:64) + ":enable='between(t,17.2,24.2)'",
                width:1920, height:1080, fps:24);
            var middle = await Scan(cut);
            Require(middle.State == ProgrammeAdState.Detected && middle.Hits.Single().Seconds is >=17.2 and <24.2,
                "1080p 实际视频中段 7 秒推广片段，前后原画无广告");
            var clear = await Make(dir,"澳门新葡京 注册送彩金",30,
                Draw("这一次我真的没有去澳门赌场", "(w-tw)/2:y=h-th-28", 32) + "," +
                Draw("字幕组  WWW.TEST.INVALID","22:y=22",25));
            var clean = await Scan(clear);
            Require(clean.State == ProgrammeAdState.NoEvidence && clean.Caption == "未知",
                "不以文件名、正常对白、字幕组网址或固定画面代替识别");
            string[][] captions = [
                ["我还以为你已经走了","让我们今天就动身吧","这个时候该说什么呢","老师要我们早点回来","你见过书里写的那个故事吗","你还记得那天发生的事吗"],
                ["我還以為你已經走了","讓我們今天就動身吧","這個時候該說什麼呢","老師要我們早點回來","你見過書裡寫的那個故事嗎","你還記得那天發生的事嗎"]
            ];
            foreach (var track in captions)
            {
                var lang = track == captions[0] ? "简中" : "繁中";
                var fixture = await Make(dir, lang, 36, string.Join(",", track.Select((row,i) =>
                    Draw(row, "(w-tw)/2:y=h-th-22", 32) + $":enable='gte(t,{i*6})*lt(t,{(i+1)*6})'")));
                var report = await Scan(fixture);
                Require(report.State == ProgrammeAdState.NoEvidence && report.Caption == lang, "从变化的底部对白识别" + lang);
            }
            var motion = await Make(dir, "motion", 42,
                Draw("澳門新葡京  註冊送彩金", "w-tw-22:y=22", 38) + ":enable='gte(t,35)'",
                "testsrc2=alpha=120", 1280, 720, 12);
            var tail = await Scan(motion);
            Require(tail.State == ProgrammeAdState.Detected && tail.Hits.Single().Seconds >= 35,
                "动态画面末尾 7 秒繁体叠字");
            ForeignCaptionChecks();
            await GuardChecks(dir, watermarks);
            await VerifyGate(dir, clear, watermarks);
            await VerifyDialogueOcr(dir);
            Console.WriteLine($"ProgrammeAdCheck PASS {total}");
        }
        finally {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            RuntimePaths.TestDirectory = null;
            Directory.Delete(dir, true);
        }
    }
}
