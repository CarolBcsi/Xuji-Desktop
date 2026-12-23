# tests/Xuji.Tests/FeedRefreshTests.cs

- FeedRefreshTests · class · L6-L85 — public static class FeedRefreshTests
- Fake · class · L8-L10 — sealed class Fake(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply):HttpMessageHandler
- SendAsync · method · L9-L9 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>reply(request,token);
- Run · method · L11-L11 — public static void Run(string temp,Action<bool,string> check)=>RunAsync(temp,check).GetAwaiter().GetResult();
- RunAsync · method · L12-L84 — static async Task RunAsync(string temp,Action<bool,string> check)
