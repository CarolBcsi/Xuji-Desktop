# tests/Xuji.Tests/FeedPauseTests.cs

- FeedPauseTests · class · L4-L90 — public static class FeedPauseTests
- Clock · class · L5-L8 — sealed class Clock:TimeProvider
- GetUtcNow · method · L7-L7 — public override DateTimeOffset GetUtcNow()=>Now;
- Reply · class · L9-L11 — sealed class Reply(Func<HttpResponseMessage> send):HttpMessageHandler
- SendAsync · method · L10-L10 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)=>Task.FromResult(send());
- Run · method · L12-L89 — public static async Task Run(string temp,Action<bool,string> check)
