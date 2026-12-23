using System.IO;
using System.Text.Json;
using Xuji.Core;

static partial class Program {
    static async Task BatchTransferChecks(){
        var inputs=Enumerable.Range(1,4).Select(ep=>{
            var item=new CreatorQueueItem(ep,(ep%2+10).ToString(),"样片"+ep,ep,"样片 第"+ep+"话",ep+".mp4","done","pending",
                false,false,false,false,null,true);
            return item with{Fresh=new("mock","show"+ep,ep,1,ep,ep,new string((char)('A'+ep),64),item,"简中")};
        }).ToArray();
        var both=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active=0,writing=0,done=0;
        var original=Enumerable.Range(1,50).Select(i=>new DirectoryVideo(i,$"BV{i:D10}",$"已有第{i}话",0,"公开")).ToArray();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,original,[],1);
        var all=original.ToList();
        Task<string> Page(int page)=>Task.FromResult(JsonSerializer.Serialize(new{code=0,total=all.Count,
            rows=all.Skip(50*(page-1)).Take(50).Select(v=>new{aid=v.Aid,bvid=v.Bvid,title=v.Title,state=v.State,reason=v.Reason})}));
        using var gate=new PostingBatchGate(31);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await NativeBatchTransfer.RunAsync(inputs,2,async (row,i,token)=>{
            using var turn=gate.CreateTurn(row);
            var parallel=Interlocked.Increment(ref active);
            if(parallel>2)throw new Exception("超出并行范围");
            if(parallel==2)both.TrySetResult();
            await both.Task.WaitAsync(token);
            await turn.EnterAsync(token);
            if(Interlocked.Increment(ref writing)!=1)throw new Exception("发生并行提交");
            await gate.RecheckAsync(directory,Page,token.ThrowIfCancellationRequested);
            var receipt=new NativePost(31,long.Parse(row.Collection),row.Episode,row.Title,row.FreshSha256!,
                100+i,$"BV{100+i:D10}","已受理",DateTimeOffset.UtcNow);
            all.Insert(0,new(receipt.Aid,receipt.Bvid,receipt.Title,-30,"审核中"));
            turn.Accepted(receipt);
            done++;Interlocked.Decrement(ref writing);Interlocked.Decrement(ref active);
        },deadline.Token);
        Check(done==4&&both.Task.IsCompletedSuccessfully&&all.Count==54,"两个合集并发传输，提交与回执串行，允许本批新增稿件使目录跨页");
        all[0]=all[0] with{Title="未知同名稿"};
        try{await gate.RecheckAsync(directory,Page,()=>{});throw new Exception("未检查受理身份");}
        catch(InvalidDataException){Check(true,"已受理稿身份变更拦截后续批内提交");}
        all[0]=all[0] with{Title=inputs.Single(x=>x.Index==all[0].Aid-99).Title};
        all[^1]=all[^1] with{State=-2};
        try{await gate.RecheckAsync(directory,Page,()=>{});throw new Exception("未检查旧稿变化");}
        catch(InvalidDataException){Check(true,"批内新稿不掩盖原目录状态变化");}
        using var halted=new PostingBatchGate(31);
        using(var unknown=halted.CreateTurn(inputs[0]))await unknown.EnterAsync(deadline.Token);
        using var next=halted.CreateTurn(inputs[1]);
        try{await next.EnterAsync(deadline.Token);throw new Exception("前序提交不明还在继续");}
        catch(InvalidDataException){Check(true,"上一条提交结果不明暂停后续提交");}
        int called=0;
        try{await NativeBatchTransfer.RunAsync(inputs,1,(_,_,_)=>{called++;throw new InvalidDataException("停止");},deadline.Token);}
        catch(InvalidDataException){}
        Check(called==1,"首条失败后不继续领取新的批量任务");
        try{await NativeBatchTransfer.RunAsync([inputs[0],inputs[0]],2,(_,_,_)=>Task.CompletedTask,deadline.Token);
            throw new Exception("允许不同任务重复占用同一集");}
        catch(InvalidDataException){Check(true,"同一批不能两次占用同一集");}
    }
}
