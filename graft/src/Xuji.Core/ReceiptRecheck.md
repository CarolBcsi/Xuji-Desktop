# src/Xuji.Core/ReceiptRecheck.cs

- ReceiptWork · class · L3-L19 — public sealed record ReceiptWork(string Attempt,string Account,string Show,int Season,int Episode,
- Kind · variable · L5-L5 — public string Kind=>Accepted?"已受理 · 待回读":"结果未知 · 待回账";
- Part · variable · L6-L6 — public string Part=>$"S{Season} · 第 {Episode} 集";
- Next · variable · L7-L7 — public string Next=>NextCheck?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"下次运行时";
- Detail · variable · L8-L18 — public string Detail=>Reason switch
- Store · class · L20-L105 — public sealed partial class Store
- InitRecheck · method · L21-L24 — void InitRecheck()=>Exec("""
- PendingReadbacks · method · L25-L32 — Dictionary<string,RecoveryState> PendingReadbacks()
- PendingReceipts · method · L33-L53 — public List<ReceiptWork> PendingReceipts()
- RequestReceiptCheck · method · L54-L64 — public bool RequestReceiptCheck(ReceiptWork selection,long generation)
- ReadBackOnly · method · L65-L104 — async Task ReadBackOnly(IOfflinePlatform platform,Delivery delivery,SubmissionRow row,long generation,CancellationToken token)
