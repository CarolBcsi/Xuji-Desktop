using Xuji.Core;
static class LargeTransfer {
    public static async Task Run(string temp,Action<bool,string> check){
        // Synthetic payload, not a video or proof of media validity.
        const long size=1L<<30;
        var root=Directory.CreateDirectory(Path.Combine(temp,"transfer")).FullName;
        var input=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var source=Path.Combine(input,"tiny.bin");
        File.WriteAllText(source,"synthetic");
        var dst=Path.Combine(root,"payload.bin");
        var database=Path.Combine(root,"queue.db");
        using var s=new Store(database);
        var id=s.EnsureMediaFixture();
        s.SetPermission(id,"upload",true);s.StartDrill();
        var handle=s.EnqueueRender(id,source,source,dst,source,source);
        var job=s.ClaimRender()!;
        using(var f=new FileStream(dst,FileMode.CreateNew))f.SetLength(size);
        try{
            s.FinishRender(job,new(dst,job.SourceHash,job.TailHash,MediaEngine.Hash(dst),new(1,2,2,true,"synthetic")),"");
            s.BindDelivery(handle,1,1);
            s.SetTransferOnly(true);
            var platform=new MemoryPlatform();
            var work=Task.Run(()=>s.ProcessDelivery(platform,default));
            using(var ui=new Store(database)){
                for(int i=0;i<1000&&!work.IsCompleted;i++){
                    var transfer=ui.Transfers().SingleOrDefault();
                    if(transfer is {Bytes:>0 and <size}){
                        ui.SetScopePaused("upload","",true);
                        check(transfer.Speed>0&&transfer.EtaSeconds>0&&transfer.Percent<100,"live bytes speed percent ETA");
                        break;
                    }
                    await Task.Delay(10);
                }
            }
            await work;
            var partial=s.Transfers().Single();
            check(partial.State=="已中断"&&partial.Bytes>0&&partial.Bytes<size&&platform.SubmitCalls==0,"pause interrupts GiB transfer before submit");
            s.Stop();
            using var reopened=new Store(database);
            reopened.StartDrill();reopened.SetScopePaused("upload","",false);
            var generation=reopened.Control().Generation;
            var second=Task.Run(()=>reopened.ProcessDelivery(platform,default,generation));
            TransferProgress? frozen=null;
            using(var ui=new Store(database)){
                for(int i=0;i<1800&&!second.IsCompleted;i++){
                    if(ui.Transfers().SingleOrDefault() is {State:"传输中",Bytes:>0 and <size}){
                        ui.Stop();
                        frozen=ui.Transfers().Single();
                        ui.StartDrill();
                        break;
                    }
                    await Task.Delay(10);
                }
            }
            await second;
            check(frozen is {State:"已中断",Speed:0,Bytes:>0 and <size}&&frozen.EtaSeconds==null,"01-04 长传 全局停止同步冻结可见进度与速度");
            check(reopened.Transfers().Single()==frozen&&platform.SubmitCalls==0&&reopened.Submissions().Count==0,"01-04 长传 立即重启后旧传输的迟到回调不能更新结果或产生受理");
            await reopened.ProcessDelivery(platform,default,generation);
            check(reopened.Transfers().Single()==frozen,"01-04 长传 旧代次重新派发不续传");
            await reopened.ProcessDelivery(platform,default,reopened.Control().Generation);
            var done=reopened.Transfers().Single();
            check(done.State=="已传完"&&done.Bytes==size&&done.Reused>=partial.Bytes&&done.Percent==100,"GiB resumes confirmed blocks after reopen");
            for(int i=0;i<4;i++)await reopened.ProcessDelivery(platform,default);
            check(reopened.Transfers().Single()==done&&!reopened.Submissions().Any(),"refresh does not repeat transfer or submit");
            reopened.SetTransferOnly(false);
            await reopened.ProcessDelivery(platform,default);
            check(reopened.Transfers().Single().Reused==size&&platform.SubmitCalls==1,"full receipt reused after hold without resending GiB");
            reopened.Stop();
        }finally{File.Delete(dst);}
    }
}
