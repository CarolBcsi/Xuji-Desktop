# tests/CreatorTransportCheck/Program.cs

- LocalRoute · class · L120-L124 — sealed class LocalRoute(Uri? proxy):IWebProxy
- Credentials · variable · L121-L121 — public ICredentials? Credentials{get;set;}
- GetProxy · method · L122-L122 — public Uri? GetProxy(Uri destination)=>proxy;
- IsBypassed · method · L123-L123 — public bool IsBypassed(Uri host)=>proxy==null;
- Loopback · class · L126-L193 — sealed class Loopback:IDisposable
- Requests · variable · L131-L131 — internal int Requests=>Volatile.Read(ref requests);
- Address · variable · L132-L132 — internal Uri Address{get;}
- Pause · class · L133-L136 — internal sealed class Pause
- PauseNext · method · L138-L142 — internal Pause PauseNext()
- Loopback · method · L143-L149 — internal Loopback(string name,CancellationToken ct)
- Run · method · L150-L157 — async Task Run(CancellationToken ct)
- Serve · method · L158-L187 — async Task Serve(TcpClient client,int id,CancellationToken ct)
- Dispose · method · L188-L192 — public void Dispose()
