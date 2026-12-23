# tests/Xuji.Tests/ReceiptFaultTests.cs

- ReceiptFaultTests · class · L3-L101 — public static class ReceiptFaultTests
- Adapter · class · L4-L16 — sealed class Adapter : IOfflinePlatform
- Reply · method · L9-L9 — OfflineReceipt Reply(string account,string attempt)=>new(account,attempt,0,Aid,"BV"+Aid.ToString("D10"),DateTimeOffset.UtcNow);
- Submit · method · L10-L12 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation)
- Find · method · L13-L15 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation)
- Run · method · L18-L100 — public static async Task Run(string temp,Action<bool,string> check)
