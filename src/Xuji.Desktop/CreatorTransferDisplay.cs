using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Already merged parts advance total completion but transfer zero bytes in
    // this run. Derive ETA only from this run's measured network progress.
    internal static (double Fraction,double BytesPerSecond,string Label) DescribeTransfer(
        NativeProgress progress,TimeSpan elapsed){
        if(progress.Total<=0)return (0,0,progress.Step);
        var bytes=Math.Clamp(progress.Bytes,0,progress.Total);
        double fraction=bytes==progress.Total?1d:Math.Min(Math.BitDecrement(1d),(double)bytes/progress.Total);
        // Percentage formatting rounds the last fraction up to 100%.
        // Keep the exact byte comparison authoritative, even for large totals.
        string label=$"{progress.Step} · {(bytes==progress.Total?1d:Math.Min(.99,fraction)):P0}";
        if(progress.NewBytes<=0||elapsed.TotalSeconds<=0)
            return (fraction,0,progress.ReusedBytes>0?label+" · 已核对上次进度":label);
        double rate=Math.Min(bytes,progress.NewBytes)/Math.Max(.01,elapsed.TotalSeconds);
        if(rate<=0)return (fraction,0,label);
        label+=$" · {rate/1048576:F1} MiB/s";
        if(progress.Total>bytes){
            double seconds=(progress.Total-bytes)/rate;
            label+=seconds>=86400?" · 预计超过一天":
                $" · 预计剩余 {TimeSpan.FromSeconds(Math.Ceiling(seconds)):hh\\:mm\\:ss}";
        }
        return (fraction,rate,label);
    }
}
