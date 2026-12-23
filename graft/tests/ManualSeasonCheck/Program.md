# tests/ManualSeasonCheck/Program.cs

- Program · class · L12-L248 — static class Program
- Name · method · L14-L14 — static string Name(int n)=>$"第{n}话【{Show}】【简中字幕】";
- Bv · method · L15-L15 — static string Bv(int n)=>$"BV{n:D10}";
- Check · method · L16-L18 — static void Check(bool ok,string label)
- Profile · class · L19-L24 — sealed class Profile:ICreatorProfile
- ProtectAndSave · method · L20-L20 — public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
- OpenProtected · method · L21-L23 — public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new
- Service · class · L25-L73 — sealed class Service(string mode):HttpMessageHandler
- SendAsync · method · L28-L72 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
- Tree · method · L74-L78 — static IEnumerable<DependencyObject> Tree(DependencyObject node)
- Ui · method · L79-L163 — static void Ui(string folder,Store db,CreatorDirectory data)
- Run · method · L164-L232 — static async Task Run(string folder,string mode)
- Main · method · L233-L247 — [STAThread] static int Main()
