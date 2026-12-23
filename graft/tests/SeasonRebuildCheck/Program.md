# tests/SeasonRebuildCheck/Program.cs

- Program · class · L5-L154 — static class Program
- Check · method · L6-L9 — static void Check(bool ok,string message)
- Title · method · L10-L10 — static string Title(int id)=>id%10==1?"冬日星港":"夏季旅途";
- Video · method · L11-L11 — static string Video(int aid)=>$"第{aid%10}话【{Title(aid/10)}】【简中字幕】";
- BV · method · L12-L12 — static string BV(int aid)=>"BV"+aid.ToString("D10");
- Profile · class · L14-L19 — sealed class Profile:ICreatorProfile
- ProtectAndSave · method · L15-L15 — public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
- OpenProtected · method · L16-L18 — public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new
- Fake · class · L20-L89 — sealed class Fake:HttpMessageHandler,IBangumiSynopsis
- LookupAsync · method · L25-L26 — public Task<string> LookupAsync(int subject,int? episode,CancellationToken ct)=>
- Season · method · L27-L28 — object Season(int id)=>new{id,mid=99,title=Title(id),cover=Cover,desc="这是中文剧情简介。",
- SendAsync · method · L29-L88 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
- Main · method · L90-L93 — static async Task Main()
- Run · method · L94-L153 — static async Task Run(string mode)
