# src/Xuji.Core/NativePartUpload.cs

- NativePartUpload · class · L7-L135 — internal sealed class NativePartUpload : IDisposable
- NativePartUpload · method · L10-L10 — NativePartUpload(){}
- Dispose · method · L11-L14 — public void Dispose()
- Freeze · method · L15-L16 — internal static CreatorQueueItem Freeze(CreatorQueueItem item)=>item.Parts==null?item:
- ReceiptDigest · method · L17-L18 — internal static string? ReceiptDigest(CreatorQueueItem item)=>
- Issue · method · L22-L67 — internal static string? Issue(CreatorQueueItem item,string expected)
- OpenAsync · method · L69-L118 — internal static async Task<NativePartUpload> OpenAsync(CreatorQueueItem item,string expected,Store db,
- PartProgress · class · L119-L121 — sealed class PartProgress(IProgress<NativeProgress> report,long total,long sent,int index,int count):IProgress<NativeProgress>
- Report · method · L120-L120 — public void Report(NativeProgress update)=>report.Report(new($"第 {index}/{count} P · {update.Step}",sent+update.Bytes,total));
- TransferAsync · method · L122-L134 — internal async Task<string[]> TransferAsync(NativeCreator creator,Action guard,IProgress<NativeProgress> progress,CancellationToken ct)
- Store · class · L137-L139 — public sealed partial class Store
- PartIsLocal · method · L138-L138 — internal static bool PartIsLocal(FileStream stream)=>SingleLocalMedia(stream);
