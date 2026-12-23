# tests/CreatorNetworkCheck/Program.cs

- Program · class · L13-L544 — static partial class Program
- Member · method · L15-L15 — static FieldInfo Member(object target,string name)=>target.GetType().GetField(name,Flags)??throw new MissingFieldException(name);
- Read · method · L16-L16 — static T Read<T>(object target,string name)=>(T)Member(target,name).GetValue(target)!;
- Set · method · L17-L17 — static void Set(object target,string name,object? value)=>Member(target,name).SetValue(target,value);
- Check · method · L19-L22 — static void Check(bool condition,string label)
- Main · method · L23-L32 — [STAThread] static int Main(string[] args)
- QueueSnapshotPagingChecks · method · L33-L85 — static void QueueSnapshotPagingChecks()
- QueueControlMcpChecks · method · L86-L286 — static void QueueControlMcpChecks()
- Verify · method · L287-L457 — static async Task Verify()
- StartupChecks · method · L458-L496 — static async Task StartupChecks()
- DirectoryFixture · class · L497-L543 — sealed class DirectoryFixture:HttpMessageHandler
- Season · method · L505-L505 — object Season(int id)=>new{id,title=Rename&&id==73?"新合集":"合集"+id,epCount=0,state=0,mid=99};
- Members · method · L506-L510 — object Members(Uri uri)
- SendAsync · method · L511-L542 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
