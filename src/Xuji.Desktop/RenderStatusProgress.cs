using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

// FFmpeg and file checks run away from the dispatcher. Keep only the latest
// message, with a clock that also advances between media-tool progress blocks.
internal sealed class RenderStatusProgress : IRenderStageProgress,IDisposable {
    sealed record Update(string Text,double? Fraction,long Received);
    readonly Stopwatch elapsed=Stopwatch.StartNew();
    readonly DispatcherTimer timer;
    readonly TextBlock status;
    readonly ProgressBar bar;
    readonly Func<bool> current;
    readonly string task;
    readonly bool wasIndeterminate;
    readonly double previousValue;
    Update latest=new("正在准备出片…",null,0);
    Update? displayed;
    long lastSeconds=-1;
    bool disposed;

    public RenderStatusProgress(TextBlock status,ProgressBar bar,Func<bool> current,string task=""){
        this.status=status;this.bar=bar;this.current=current;
        this.task=task.Length==0?"":" · "+task;
        wasIndeterminate=bar.IsIndeterminate;previousValue=bar.Value;
        timer=new DispatcherTimer(DispatcherPriority.Background,status.Dispatcher){Interval=TimeSpan.FromMilliseconds(500)};
        timer.Tick+=Refresh;
        Refresh(null,EventArgs.Empty);
        timer.Start();
    }
    public void Report(string message)=>Volatile.Write(ref latest,new(message,null,elapsed.ElapsedMilliseconds/1000));
    public void ReportStage(string message,double fraction)=>Volatile.Write(ref latest,new(message,
        double.IsFinite(fraction)?Math.Clamp(fraction,0,.999):null,elapsed.ElapsedMilliseconds/1000));
    string Time=>$"{(int)elapsed.Elapsed.TotalHours:00}:{elapsed.Elapsed:mm\\:ss}";
    void Refresh(object? sender,EventArgs args){
        if(disposed||!current())return;
        var next=Volatile.Read(ref latest);
        long seconds=elapsed.ElapsedMilliseconds/1000;
        if(ReferenceEquals(next,displayed)&&lastSeconds==seconds)return;
        lastSeconds=seconds;
        if(!ReferenceEquals(next,displayed)){
            bar.IsIndeterminate=next.Fraction==null;
            bar.Value=bar.Minimum+(bar.Maximum-bar.Minimum)*(next.Fraction??0);
            displayed=next;
        }
        long age=seconds-next.Received;
        string waiting=age>=10&&next.Fraction!=null?$" · {age} 秒未收到新进度，最近一次":"";
        status.Text=$"已用 {Time}{waiting} · {next.Text}{task}";
    }
    internal string Finish(){Dispose();return "出片用时 "+Time;}
    public void Dispose(){
        if(disposed)return;
        disposed=true;elapsed.Stop();timer.Stop();timer.Tick-=Refresh;
        if(!current())return;
        bar.Value=previousValue;bar.IsIndeterminate=wasIndeterminate;
    }
}
