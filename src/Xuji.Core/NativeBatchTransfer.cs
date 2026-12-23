namespace Xuji.Core;

internal static class NativeBatchTransfer {
    // Bounded transfers with fail-stop scheduling. Siblings already transferring
    // finish their current safe step and observe the shared cancellation token.
    internal static async Task RunAsync(CreatorQueueItem[] items,int parallelism,
        Func<CreatorQueueItem,int,CancellationToken,Task> transfer,CancellationToken ct){
        if(parallelism is <1 or >3||items.Length==0||
           items.DistinctBy(x=>(x.Collection,x.Episode)).Count()!=items.Length)
            throw new InvalidDataException("请核对批次集号与并行数量。");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        int next=-1;
        Exception? first=null;
        async Task Worker(){
            try{
                while(!cancel.IsCancellationRequested){
                    int index=Interlocked.Increment(ref next);
                    if(index>=items.Length)return;
                    await transfer(items[index],index,cancel.Token).ConfigureAwait(false);
                }
            }catch(Exception ex){
                Interlocked.CompareExchange(ref first,ex,null);
                await cancel.CancelAsync();
            }
        }
        var workers=Enumerable.Range(0,Math.Min(parallelism,items.Length)).Select(_=>Task.Run(Worker)).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        if(first!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        ct.ThrowIfCancellationRequested();
    }
}
