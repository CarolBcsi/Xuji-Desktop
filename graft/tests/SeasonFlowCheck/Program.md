# tests/SeasonFlowCheck/Program.cs

- Program · class · L6-L289 — static partial class Program
- Label · method · L8-L8 — static string Label(int n)=>$"第{n}话【{Show}】【简中字幕】";
- Code · method · L9-L9 — static string Code(int n)=>"BV"+n.ToString("D10");
- Assert · method · L10-L12 — static void Assert(bool condition,string label)
- Reject · method · L13-L16 — static void Reject(Action action)
- Profile · class · L17-L22 — sealed class Profile:ICreatorProfile
- ProtectAndSave · method · L18-L18 — public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
- OpenProtected · method · L19-L21 — public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new
- Fixture · class · L23-L125 — sealed partial class Fixture:HttpMessageHandler,IBangumiSynopsis
- LookupAsync · method · L24-L30 — public Task<string> LookupAsync(int subject,int? episode,CancellationToken token)
- SendAsync · method · L49-L124 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token)
- Main · method · L126-L146 — static async Task Main(string[] args)
- Run · method · L147-L218 — static async Task Run(string[] args,string folder,string file)
- DelayedOrderCheck · method · L219-L269 — static async Task DelayedOrderCheck(string folder)
- Review · method · L270-L288 — static async Task Review(NativeCreator creator,Fixture fixture,Store db,string path,NativePost post)
