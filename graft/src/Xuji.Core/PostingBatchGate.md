# src/Xuji.Core/PostingBatchGate.cs

- PostingBatchGate · class · L7-L71 — internal sealed class PostingBatchGate(long uid) : IDisposable
- CreateTurn · method · L11-L11 — internal Turn CreateTurn(CreatorQueueItem item)=>new(this,item);
- Turn · class · L12-L35 — internal sealed class Turn(PostingBatchGate owner,CreatorQueueItem item):IDisposable
- EnterAsync · method · L14-L20 — internal async Task EnterAsync(CancellationToken token)
- Accepted · method · L21-L28 — internal void Accepted(NativePost receipt)
- Dispose · method · L29-L34 — public void Dispose()
- Uid · variable · L36-L36 — long Uid=>uid;
- RecheckAsync · method · L37-L69 — internal async Task RecheckAsync(CreatorDirectory directory,Func<int,Task<string>> fetch,Action guard)
- Dispose · method · L70-L70 — public void Dispose()=>serial.Dispose();
