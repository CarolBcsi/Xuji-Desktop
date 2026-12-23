# tests/FlowPauseCheck/Program.cs

- Program · class · L9-L189 — static class Program
- Check · method · L12-L15 — static void Check(bool ok,string message)
- Get · method · L16-L16 — static T Get<T>(object host,string field)=>(T)host.GetType().GetField(field,Members)!.GetValue(host)!;
- Set · method · L17-L17 — static void Set(object host,string field,object? value)=>host.GetType().GetField(field,Members)!.SetValue(host,value);
- Click · method · L18-L18 — static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
- Main · method · L19-L42 — [STAThread] static int Main()
- VerifyEvents · method · L43-L99 — static void VerifyEvents()
- VerifyHiddenPanels · method · L100-L129 — static async Task VerifyHiddenPanels()
- VerifyDesktop · method · L130-L188 — static async Task VerifyDesktop()
