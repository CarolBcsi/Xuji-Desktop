using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void PriorityLaneChecks(NativeAutoSlot grant,CreatorQueueItem ordinary,CreatorQueueItem row,
        LocalQueueEntry local,LocalQueueEntry extension){
        var previous=grant.PriorityTurn;
        try{
            var focus=new UploadPriorityTarget("73",0,"splithold",503);
            var first=row with{Collection="73",Title="第12话",File="split-12.mp4"};
            var second=first with{Episode=11,Index=21,Title="第11话",File="split-11.mp4"};
            var normal=ordinary with{Index=44,Title="普通稿",File="other.mp4"};
            var order=new UploadPriorityOrder([focus]);
            var candidates=new[]{normal,first,second};
            var pick=new CreatorPick(normal,"普通优先",3,[]){Choices=candidates};
            var split=new AutoQueuePanel.SeriesQueue();
            var request=new SeriesPartRequest(99,73,Guid.NewGuid(),EpisodeSplit.DefaultSeries,first);
            var another=request with{Item=second};
            split.Add(request,false);
            split.Add(another,false);
            grant.PriorityTurn=UploadPriorityTurn.For(order,candidates,[]);
            var turn=grant.PriorityTurn;
            Check(turn.Active&&turn.Allows(first)&&turn.Allows(second)&&!turn.Allows(normal)&&
                AutoQueuePanel.ForegroundPick(split,split.Executable(pick),grant).Next==null,
                "整部优先的切片还没完成，不能让普通稿提前占用名额");
            var ready=new AutoQueuePanel.SeriesQueue();
            ready.Add(request,true);ready.Add(another,true);
            var head=AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),grant);
            Check(head.Next==first&&head.Choices.SequenceEqual([first,second])&&pick.Choices.SequenceEqual(candidates),
                "整部优先同时影响实际领取和候选顺序，原列表不变");
            EpisodePart[] parts=[new(1,"P1","a.mp4",new string('A',64),0,10),new(2,"P2","b.mp4",new string('B',64),10,10)];
            var staged=new NativeSeriesTransfer(request,parts,()=>{});
            Set(grant,"parallelSeries",staged);
            Check(!CreatorWorkspace.UseSecondSeriesLane(grant,first,staged)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,normal,staged)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,second with{File="A.MP4"},staged)&&
                CreatorWorkspace.UseSecondSeriesLane(grant,second,staged)&&
                AutoQueuePanel.ForegroundPick(ready,ready.Executable(pick),grant).Next==second,
                "不同集可并行，同集、共享文件、普通稿和已领取集不抢位置");
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],grant.CurrentPriorityClaims());
            Check(grant.PriorityTurn.Active&&!grant.PriorityTurn.Allows(normal),"最后一集在传输时优先仍有效");
            Set(grant,"parallelSeries",null);
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],grant.CurrentPriorityClaims());
            Check(!grant.PriorityTurn.Active&&grant.PriorityTurn.Allows(normal)&&
                !CreatorWorkspace.UseSecondSeriesLane(grant,second,staged),"本轮可投的优先任务耗尽后接回普通排片");
            var single=order.Change("73",11,focus with{Episode=11});
            grant.PriorityTurn=UploadPriorityTurn.For(single,candidates,[]);
            Check(single.Rank(second)<single.Rank(first)&&AutoQueuePanel.ForegroundPick(ready,pick,grant).Next==second,
                "可从已优先的整部再抽一集排在它之前");
            var restored=single.Change("73",11,null);
            Check(restored.Rank(first)==restored.Rank(second)&&restored.Rank(normal)==int.MaxValue,
                "单独撤销该集不会消除整部优先");
            grant.PriorityTurn=UploadPriorityTurn.For(order,[normal],[(73,12)]);
            Check(grant.PriorityTurn.Active&&!grant.PriorityTurn.Allows(normal),"本轮已有原片待出片的目标继续优先");
            var plan=new NativeQueuePlan(null!,[local,extension],2,0,0,[]);
            grant.PriorityTurn=new(new([new("72",0,"longhold",502)]),0);
            Check(plan.Next(PriorityMode.Gaps,true,grant)==extension,"出片同样遵守优先番，保留其他通道");
        }finally{
            Set(grant,"parallelSeries",null);
            grant.PriorityTurn=previous;
        }
    }
}
