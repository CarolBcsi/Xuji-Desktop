using System.Diagnostics;
using Xuji.Core;

// Compiled only into offline fixtures with two in-memory HTTP peers.
internal sealed class VirtualPreuploadSchedule:NativePreuploadSchedule {
    internal static readonly VirtualPreuploadSchedule Clock=new();
    internal DateTimeOffset Now=DateTimeOffset.UtcNow;
    internal Action? Waiting{get;set;}
    long tick;
    protected override DateTimeOffset UtcNow()=>Now;
    protected override long Timestamp()=>tick;
    internal void Advance(TimeSpan delay){
        Now+=delay;
        tick+=(long)Math.Ceiling(delay.TotalSeconds*Stopwatch.Frequency);
    }
    protected override Task Delay(TimeSpan wait,CancellationToken ct){
        Waiting?.Invoke();
        ct.ThrowIfCancellationRequested();
        Advance(wait);
        return Task.CompletedTask;
    }
}
