# tests/QueueAcceptanceCheck/Program.cs

- Program · class · L8-L152 — static class Program
- Read · method · L11-L11 — static T Read<T>(object target,string name)=>(T)target.GetType().GetField(name,Flags)!.GetValue(target)!;
- Set · method · L12-L12 — static void Set(object target,string name,object? value)=>target.GetType().GetField(name,Flags)!.SetValue(target,value);
- Invoke · method · L13-L13 — static object? Invoke(object target,string name,params object?[] args)=>target.GetType().GetMethod(name,Flags)!.Invoke(target,args);
- Cell · method · L14-L14 — static T Cell<T>(object row,string name)=>(T)row.GetType().GetProperty(name)!.GetValue(row)!;
- Check · method · L15-L18 — static void Check(bool ok,string label)
- Main · method · L19-L34 — [STAThread] static int Main(string[] args)
- Item · method · L35-L44 — static CreatorQueueItem Item(int episode,string render="done",bool review=false)
- Pick · method · L45-L50 — static CreatorPick Pick(CreatorQueueItem[] items,Store? db=null,PriorityMode mode=PriorityMode.Normal,bool ascending=false)
- Preferences · method · L51-L66 — static void Preferences()
- Selection · method · L67-L79 — static void Selection()
- FullPlan · method · L80-L115 — static void FullPlan()
- LiveOrder · method · L116-L151 — static async Task LiveOrder()
