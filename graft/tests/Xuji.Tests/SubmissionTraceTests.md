# tests/Xuji.Tests/SubmissionTraceTests.cs

- SubmissionTraceTests · class · L2-L62 — static class SubmissionTraceTests
- Clock · class · L3-L6 — sealed class Clock:TimeProvider
- GetUtcNow · method · L5-L5 — public override DateTimeOffset GetUtcNow()=>Now;
- Remote · class · L7-L22 — sealed class Remote(Clock clock):ISubmissionAdapter
- Submit · method · L11-L17 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation)
- Find · method · L18-L21 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation)
- Run · method · L23-L61 — internal static async Task Run(string temp,Action<bool,string> check)
