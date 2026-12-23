# tests/Xuji.Tests/FeedDownloadTests.cs

- FeedDownloadTests · class · L8-L116 — public static class FeedDownloadTests
- Fixture · class · L9-L11 — sealed class Fixture(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler
- SendAsync · method · L10-L10 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken ct)=>Task.FromResult(send(message));
- Report · method · L12-L12 — sealed class Tick(Action<long> action):IProgress<long> {public void Report(long value)=>action(value);}
- Tick · class · L12-L12 — sealed class Tick(Action<long> action):IProgress<long> {public void Report(long value)=>action(value);}
- Loopback · class · L15-L22 — sealed class Loopback(int port):HttpMessageHandler
- SendAsync · method · L17-L20 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken ct)
- Dispose · method · L21-L21 — protected override void Dispose(bool disposing){if(disposing)local.Dispose();base.Dispose(disposing);}
- Run · method · L23-L23 — public static void Run(string temp,Action<bool,string> check)=>RunAsync(temp,check).GetAwaiter().GetResult();
- RunAsync · method · L24-L115 — static async Task RunAsync(string temp,Action<bool,string> check)
