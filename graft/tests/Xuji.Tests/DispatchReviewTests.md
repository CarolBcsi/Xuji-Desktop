# tests/Xuji.Tests/DispatchReviewTests.cs

- DispatchReviewTests · class · L2-L121 — static class DispatchReviewTests
- OnLookup · class · L4-L9 — sealed class OnLookup(IOfflinePlatform inner,Action change):IOfflinePlatform
- Submit · method · L5-L5 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken ct)=>throw new Exception("复核不得提交");
- Find · method · L6-L8 — public async Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken ct)
- Run · method · L10-L120 — public static async Task Run(string temp,Action<bool,string> check)
