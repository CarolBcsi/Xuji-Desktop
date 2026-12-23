# src/Xuji.Core/RenderReuse.cs

- Store · class · L5-L111 — public sealed partial class Store
- InitRenderProtection · method · L10-L15 — void InitRenderProtection()=>Exec("""
- RenderLocked · method · L17-L21 — public bool RenderLocked(long id)
- SetRenderLock · method · L22-L33 — public void SetRenderLock(RenderJob snapshot,bool locked)=>Atomic(()=>
- RenderProtection · method · L34-L47 — internal string? RenderProtection(RenderJob job)
- CompletionStamp · method · L48-L55 — string CompletionStamp(RenderJob job)
- RecordRenderCompletion · method · L56-L59 — void RecordRenderCompletion(RenderJob job)
- MatchRecipe · method · L60-L71 — void MatchRecipe(RenderJob job)
- VerifyRenderReuse · method · L74-L110 — public async Task VerifyRenderReuse(RenderJob job,CancellationToken token=default)
