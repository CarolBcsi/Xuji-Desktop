using System.Globalization;
using System.Text;

namespace Xuji.Core;

// Desktop progress bars consume the fraction directly. Logs and non-UI callers
// still receive a readable report through the original string interface.
public interface IRenderStageProgress : IProgress<string> {
    void ReportStage(string message,double fraction);
}

internal sealed class EncodeProgress(IProgress<string>? target,string label,double total,
    bool verification=false,TimeProvider? clock=null){
    long lastAdvance=Environment.TickCount64;
    long lastMediaTime=-1;
    internal long LastAdvance=>Volatile.Read(ref lastAdvance);
    internal void StartEncoder(){
        lastMediaTime=-1;
        Volatile.Write(ref lastAdvance,Environment.TickCount64);
    }
    internal static EncodeProgress? Create(IProgress<string>? sink,string label,double seconds)=>
        double.IsFinite(seconds)&&seconds>0?new(sink,label,seconds):null;
    // Integrity checks need the final raw progress block even for unattended jobs.
    Action<double,double>? observe;
    internal static EncodeProgress ForVerification(IProgress<string>? sink,double seconds,Action<double,double>? observed=null)=>
        new(sink,"整片音视频检查",seconds,true){observe=observed};
    static string Clock(double seconds){
        long whole=(long)Math.Clamp(seconds,0,3599999);
        return $"{whole/3600:00}:{whole/60%60:00}:{whole%60:00}";
    }
    internal async Task<string> ReadAsync(StreamReader pipe){
        var timer=clock??TimeProvider.System;
        var started=timer.GetTimestamp();
        var block=verification?new StringBuilder(512):null;
        bool newBlock=false;
        double time=-1,speed=0,last=-1,reportedAt=-1;
        while(await pipe.ReadLineAsync().ConfigureAwait(false) is {} line){
            if(newBlock){
                block?.Clear();newBlock=false;time=-1;speed=0;
            }
            block?.AppendLine(line);
            var at=line.IndexOf('=');
            if(at<=0)continue;
            string key=line[..at],value=line[(at+1)..].Trim();
            if(key=="out_time_us"&&long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var stamp)&&
               stamp>lastMediaTime){
                lastMediaTime=stamp;
                Volatile.Write(ref lastAdvance,Environment.TickCount64);
            }
            if(key=="progress")newBlock=true;
            if(target==null&&observe==null||!double.IsFinite(total)||total<=0)continue;
            if(key=="out_time_us"&&long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var us)&&us>=0)
                time=Math.Min(total,us/1_000_000d);
            else if(key=="speed"){
                speed=double.TryParse(value.TrimEnd('x'),NumberStyles.Float,CultureInfo.InvariantCulture,out var rate)&&
                    double.IsFinite(rate)&&rate>0?rate:0;
            }else if(key=="progress"&&value is "continue" or "end"&&time>=0&&time>=last){
                var elapsed=timer.GetElapsedTime(started).TotalSeconds;
                bool end=value=="end";
                if(!end&&elapsed-reportedAt<1)continue;
                last=time;reportedAt=elapsed;
                if(!end)observe?.Invoke(elapsed,time);
                if(target==null)continue;
                // A late ffmpeg end block still precedes media checks and publication.
                double fraction=Math.Min(time/total,.999);
                string phase=end||time>=total?verification?"核对解码结果":"正在封装":
                    speed>0&&time>0?$"本阶段预计还需 {Clock(Math.Ceiling((total-time)/speed))} · {speed:0.##}×":"正在估算剩余时间";
                string message=$"{label} · {fraction*100:0.0}% · {phase} · {Clock(time)} / {Clock(total)}";
                if(target is IRenderStageProgress ui)ui.ReportStage(message,fraction);
                else target.Report($"{message} · 本阶段已用 {Clock(elapsed)}");
            }
        }
        return block?.ToString()??"";
    }
}
