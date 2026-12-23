# tests/SeasonFlowUiCheck/UiEntry.cs

- UiEntry · class · L12-L24 — internal static class UiEntry
- Main · method · L13-L23 — [STAThread] internal static int Main(string[] args)
- Program · class · L26-L303 — static partial class Program
- Member · method · L28-L28 — static FieldInfo Member(object owner,string name)=>owner.GetType().GetField(name,Fields)??throw new MissingFieldException(name);
- Read · method · L29-L29 — static T Read<T>(object owner,string name)=>(T)Member(owner,name).GetValue(owner)!;
- Write · method · L30-L30 — static void Write(object owner,string name,object value)=>Member(owner,name).SetValue(owner,value);
- Invoke · method · L31-L31 — static Task Invoke(object owner,string name,params object[] args)=>(Task)owner.GetType().GetMethod(name,Fields)!.Invoke(owner,args)!;
- Press · method · L32-L35 — static void Press(Button button)
- RunUi · method · L37-L46 — internal static Task RunUi(string[] args)
- Evidence · method · L48-L56 — static void Evidence(FrameworkElement panel,string filename)
- Fixture · class · L57-L60 — sealed partial class Fixture
- DesktopHandoff · method · L61-L302 — static async Task DesktopHandoff(Store db,NativeCreator creator,Fixture fixture,NativeAutoSlot permit,
