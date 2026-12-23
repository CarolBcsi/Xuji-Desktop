# tests/WebPlotTranslationCheck/Program.cs

- Handler · class · L54-L56 — sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
- SendAsync · method · L55-L55 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request,ct);
