using Xuji.Core;
using Xuji.Desktop;
using Lane=Xuji.Desktop.CreatorWorkspace.RenderLane;

static partial class Program {
    static void InputBackoffChecks(LocalQueueEntry local){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var grant=NativeAutoSlot.Arm(db,99,null,true,now,true);
        var second=local with{Raw=local.Raw with{Episode=13,Path="next.mp4"},Output="next-out.mp4"};
        var plan=new NativeQueuePlan(null!,[local,second],2,0,0,[]);
        LocalQueueEntry? Next(NativeQueuePlan source,NativeAutoSlot scope)=>source.Next(PriorityMode.Normal,true,scope);
        Check(Next(plan,grant)==local&&!grant.DeferLocalInput(local,new OperationCanceledException(),now)&&
            !grant.DeferLocalInput(local,new GpuRenderException("GPU",new Exception()),now)&&
            !grant.DeferLocalInput(local,new System.IO.IOException("disk"),now)&&
            !grant.DeferLocalInput(local,new System.IO.FileNotFoundException("missing","tail.mp4"),now),
            "取消、显卡、通用存储和片尾异常不作为单集素材错误");
        Check(grant.DeferLocalInput(local,new LocalProgrammeException("音轨损坏"),now)&&
            !grant.DeferLocalInput(local,new LocalProgrammeException("旧回调"),now.AddSeconds(40))&&
            Next(plan,grant)==second&&grant.LocalInputReady(local,now.AddMinutes(2))&&
            grant.EpisodeReady("71",local.Raw.Episode,now)&&grant.OriginReady(local.Subject,now),
            "损坏原片仅暂缓当前文件，立即补上下一集，重复回调不延长冷却");
        foreach(var raw in new[]{local.Raw with{Path="alternate.mp4"},local.Raw with{Bytes=local.Raw.Bytes+1},
                local.Raw with{LastWriteUtc=local.Raw.LastWriteUtc.AddSeconds(1)}}){
            var replacement=local with{Raw=raw};
            Check(Next(plan with{Pending=[replacement,second]},grant)==replacement,
                "换源或替换后的同集原片可重新核验");
        }
        var absent=local with{Raw=local.Raw with{Path="gone.mp4"}};
        Check(grant.DeferLocalInput(absent,new System.IO.FileNotFoundException("missing",absent.Raw.Path),now)&&
            Next(plan with{Pending=[absent,second]},grant)==second,"移走原片后不反复抢占队首");
        var ad=new System.IO.InvalidDataException("画面检查不通过");
        ad.Data["AdReport"]=new ProgrammeAdReport(ProgrammeAdState.Detected,"注册推广",1,[],TimeSpan.Zero);
        Check(grant.DeferLocalInput(second,ad,now)&&Next(plan,grant)==null&&
            plan.Next(PriorityMode.Normal,true)==local,"画面检查不通过后等待下一批候选，保留本地记录");
        grant.Cancel();
        var next=NativeAutoSlot.Arm(db,99,null,true,now,true);
        Check(!grant.DeferLocalInput(local,new LocalProgrammeException("旧任务"),now.AddMinutes(5))&&
            Next(plan,grant)==null&&Next(plan,next)==local,"旧轮停止后不再排片，下一轮独立复核");
        next.HoldEpisode("71",local.Raw.Episode,now.AddHours(1));
        Check(Next(plan,next)==second,"自动出片和前台选片共同遵守已有单集等待");
        next.Cancel();
    }
    static async Task ParallelRenderSeatChecks(NativeReview row,LocalQueueEntry local,LocalQueueEntry extension,
        LocalQueueEntry split,SeriesSplitSetting policy){
        InputBackoffChecks(local);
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
