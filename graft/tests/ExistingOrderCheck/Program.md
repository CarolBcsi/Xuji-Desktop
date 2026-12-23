# tests/ExistingOrderCheck/Program.cs

- Program · class · L5-L115 — static partial class Program
- Label · method · L7-L7 — static string Label(int n)=>n==2?Name+" 第二集":$"第{n}话【{Name}】【简中字幕】";
- Code · method · L8-L8 — static string Code(int n)=>"BV"+n.ToString("D10");
- Assert · method · L9-L11 — static void Assert(bool ok,string name)
- Profile · class · L12-L17 — sealed class Profile:ICreatorProfile
- ProtectAndSave · method · L13-L13 — public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
- OpenProtected · method · L14-L16 — public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new
- Platform · class · L18-L49 — sealed class Platform:HttpMessageHandler
- SendAsync · method · L22-L48 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token)
- Run · method · L50-L95 — static async Task Run(string mode)
- Main · method · L96-L114 — static async Task Main(string[] args)
