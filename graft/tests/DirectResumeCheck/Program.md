# tests/DirectResumeCheck/Program.cs

- Program · class · L5-L255 — static class Program
- Require · method · L10-L12 — static void Require(bool ok,string name)
- Pass · method · L13-L13 — static void Pass(string name)=>Console.WriteLine($"PASS {++passed} {name}");
- Sink · class · L14-L16 — sealed class Sink(Action<string> callback):IProgress<string>
- Report · method · L15-L15 — public void Report(string value)=>callback(value);
- Handler · class · L17-L27 — sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> reply):HttpMessageHandler
- SendAsync · method · L18-L26 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
- NoHeaders · class · L28-L33 — sealed class NoHeaders:HttpMessageHandler
- SendAsync · method · L29-L32 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
- IdleFile · class · L34-L39 — sealed class IdleFile(string path,bool first):FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)
- ReadAsync · method · L35-L38 — public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
- BrokenFile · class · L40-L49 — sealed class BrokenFile(string path,long stop,bool eof):FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)
- ReadAsync · method · L41-L48 — public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
- Body · method · L50-L59 — static HttpResponseMessage Body(string file,long start=0,long? end=null,bool eof=false)
- Range · method · L60-L64 — static void Range(HttpRequestMessage req,long pos,long total)
- Identical · method · L65-L74 — static void Identical(string file,string result)
- Main · method · L75-L254 — static async Task Main(string[] args)
