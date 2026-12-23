# tests/MediaDurationCheck/Program.cs

- Stub · class · L127-L137 — sealed class Stub(Func<HttpRequestMessage,int,HttpResponseMessage> respond):HttpMessageHandler
- SendAsync · method · L129-L136 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
- NoRead · class · L138-L141 — sealed class NoRead:HttpContent
- SerializeToStreamAsync · method · L139-L139 — protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>throw new Exception("should not buffer");
- TryComputeLength · method · L140-L140 — protected override bool TryComputeLength(out long length){length=0;return false;}
