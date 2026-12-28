using Xuji.Core;
using Xuji.Desktop;
using Lane=Xuji.Desktop.CreatorWorkspace.RenderLane;

static partial class Program {
    static async Task ParallelRenderSeatChecks(NativeReview row,LocalQueueEntry local,LocalQueueEntry extension,
        LocalQueueEntry split,SeriesSplitSetting policy){
        Check(CreatorWorkspace.LaneFor(row with{Action=NativeReview.ReplacedAction,Split=policy.Recipe})==Lane.Split&&
            CreatorWorkspace.LaneFor(row with{Action=NativeReview.Second})==Lane.Long&&
            CreatorWorkspace.LaneFor(local,null)==Lane.Ordinary&&CreatorWorkspace.LaneFor(extension,null)==Lane.Long&&
            CreatorWorkspace.LaneFor(split,policy)==Lane.Split&&CreatorWorkspace.LaneFor(split,null)==Lane.Ordinary,
            "整部名单、本集分 P 修订与普通长修订各自匹配，撤销名单即回普通准备");
        static CreatorWorkspace.RenderTarget Target(LocalQueueEntry x)=>new(x.Collection,x.Raw.Episode,x.Raw.Path,x.Output);
        var seats=new CreatorWorkspace.RenderSeats();
        var a=Target(local);var b=Target(extension);var c=Target(split);
        Check(seats.TryEnter(Lane.Long,b,false,false)==true&&seats.TryEnter(Lane.Split,c,false,false)==true&&
            seats.TryEnter(Lane.Ordinary,a,false,false)==null,"长修订与分 P 同时准备，第三路等待");
        var wake=seats.Changed;
        seats.Release(Lane.Long);
        Check(wake.IsCompleted&&seats.TryEnter(Lane.Ordinary,a,false,false)==true&&
            seats.TryEnter(Lane.Long,c,false,false)==false,"普通稿补位与分 P 重叠，不能同时处理同一集");
        seats.Release(Lane.Ordinary);
        seats.Release(Lane.Split);
        Check(seats.TryEnter(Lane.Ordinary,a,true,true)==null&&seats.TryEnter(Lane.Split,c,true,true)==null&&
            seats.TryEnter(Lane.Split,c,true,false)==true&&seats.TryEnter(Lane.Long,b,true,false)==null,
            "前台结束后 Worker 与分 P 并行，长修订等候");
        seats.Release(Lane.Split);
        Check(seats.TryEnter(Lane.Split,c,true,false)==null&&seats.TryEnter(Lane.Ordinary,a,true,false)==true,
            "分 P 再次申请不能跳过此前等待的普通稿");
        seats.Release(Lane.Split);
        seats.Release(Lane.Ordinary);
        Check(seats.TryEnter(Lane.Long,b,true,false)==true,"取消等待中的分 P 不会阻塞原长修订");
        using var first=await NvencPipeline.EncoderSeatAsync(default);
        using var second=await NvencPipeline.EncoderSeatAsync(default);
        using var stop=new CancellationTokenSource();
        var pending=NvencPipeline.EncoderSeatAsync(stop.Token);
        Check(!pending.IsCompleted,"两个实际编码名额均占用时不启动第三路");
        stop.Cancel();
        try{using var ignored=await pending;throw new Exception("停止后仍领取编码名额");}
        catch(OperationCanceledException){}
        second.Dispose();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var resumed=await NvencPipeline.EncoderSeatAsync(limit.Token);
        Check(resumed!=null,"取消等待不泄漏编码位置，释放后可重新领取");
    }
}
