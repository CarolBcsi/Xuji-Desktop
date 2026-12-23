# tests/MissingSeasonCheck/Program.cs

- Program · class · L5-L211 — static class Program
- V · method · L7-L7 — static DirectoryVideo V(int n)=>new(n,"BV"+n.ToString("D10"),$"第{n}话【{Show}】【简中字幕】",0,"");
- Assert · method · L8-L11 — static void Assert(bool pass,string label)
- Dummy · class · L12-L17 — sealed class Dummy:ICreatorProfile
- ProtectAndSave · method · L13-L13 — public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
- OpenProtected · method · L14-L16 — public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new
- Service · class · L18-L83 — sealed class Service:HttpMessageHandler,IBangumiSynopsis
- LookupAsync · method · L23-L24 — public Task<string> LookupAsync(int subject,int? episode,CancellationToken token)=>
- SendAsync · method · L25-L82 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
- Envelope · class · L84-L84 — sealed record Envelope(long Uid,CreatorDirectory Snapshot);
- Main · method · L85-L109 — static async Task Main(string[] args)
- Run · method · L110-L210 — static async Task Run(string scenario)
