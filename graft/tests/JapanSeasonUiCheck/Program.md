# tests/JapanSeasonUiCheck/Program.cs

- Program · class · L10-L90 — static class Program
- Read · method · L11-L11 — static T Read<T>(object o,string field)=>(T)o.GetType().GetField(field,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(o)!;
- Check · method · L12-L15 — static void Check(bool ok,string name)
- Buttons · method · L16-L20 — static IEnumerable<Button> Buttons(DependencyObject root)
- Main · method · L21-L89 — [STAThread]
