# tests/WatchDurationCheck/Program.cs

- Log · class · L342-L344 — sealed class Log(List<string> rows):IProgress<string>
- Report · method · L343-L343 — public void Report(string value)=>rows.Add(value);
- Handler · class · L345-L352 — sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
- SendAsync · method · L346-L351 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
