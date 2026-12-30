namespace Xuji.Core;

// The workbench's background lock probe, both render lanes and old draft
// diagnostics share one allowance. Upload parts and writes never wait here.
internal sealed class OwnerReadPace(TimeProvider? provider=null) {
    readonly TimeProvider clock=provider??TimeProvider.System;
    readonly object sync=new();
    static readonly TimeSpan interval=TimeSpan.FromSeconds(4);
    long? lastStart;
    bool running;
    TimeSpan Delay(){
        var remaining=lastStart is long stamp?interval-clock.GetElapsedTime(stamp):TimeSpan.Zero;
        return remaining>TimeSpan.Zero?remaining:running?TimeSpan.FromMilliseconds(250):TimeSpan.Zero;
    }
    internal TimeSpan Remaining{get{lock(sync)return Delay();}}
    internal IDisposable? TryBegin(){
        lock(sync){
            if(running||Delay()>TimeSpan.Zero)return null;
            running=true;
            lastStart=clock.GetTimestamp();
            return new Lease(this);
        }
    }
    sealed class Lease(OwnerReadPace owner):IDisposable {
        OwnerReadPace? target=owner;
        public void Dispose(){
            if(Interlocked.Exchange(ref target,null) is {} pace)
                lock(pace.sync)pace.running=false;
        }
    }
}
