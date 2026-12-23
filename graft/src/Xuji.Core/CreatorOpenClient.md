# src/Xuji.Core/CreatorOpenClient.cs

- CreatorOpenClient · class · L10-L104 — public static partial class CreatorOpenClient
- Create · method · L14-L19 — public static HttpClient Create(string clientId,string appSecret,string accessToken)
- CheckInputs · method · L20-L25 — static void CheckInputs(string clientId,string appSecret,string accessToken)
- Target · method · L28-L40 — static Uri Target(HttpRequestMessage request)
- ListHandler · class · L42-L103 — sealed partial class ListHandler : HttpMessageHandler
- Connection · method · L44-L48 — static SocketsHttpHandler Connection()=>new()
- ListHandler · method · L52-L57 — public ListHandler(string clientId,string appSecret,string accessToken,HttpMessageHandler? offline=null)
- SendAsync · method · L58-L73 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
- Inspect · variable · L74-L74 — internal Action<byte[]>? Inspect{get;init;}
- Sign · method · L75-L92 — void Sign(HttpRequestMessage signed,string digest)
- Dispose · method · L93-L102 — protected override void Dispose(bool disposing)
