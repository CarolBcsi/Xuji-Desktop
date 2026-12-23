# src/Xuji.Desktop/WeekSweepWindow.cs

- WeekSweepWindow · class · L11-L212 — public sealed class WeekSweepWindow:Window
- Btn · method · L31-L32 — static Button Btn(string key,string title)=>new(){Name="WeekSweep"+key,Content=title,
- Note · method · L33-L34 — static TextBlock Note(string key)=>new(){Name="WeekSweep"+key,TextWrapping=TextWrapping.Wrap,
- Table · method · L35-L37 — static DataGrid Table(string key)=>new(){Name="WeekSweep"+key,IsReadOnly=true,AutoGenerateColumns=false,
- Columns · method · L38-L47 — static void Columns(DataGrid table,params (string title,string field,int width)[] columns)
- WeekSweepWindow · method · L49-L120 — public WeekSweepWindow(WeekSheet sheet,WeekRow[] selected)
- ShowDetails · method · L122-L131 — void ShowDetails()
- Reset · method · L132-L139 — void Reset()
- ValidTime · method · L140-L141 — bool ValidTime(out TimeOnly slot)=>TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,
- Buttons · method · L142-L160 — void Buttons()
- Cancel · method · L161-L164 — void Cancel()
- Run · method · L165-L183 — async void Run<T>(string message,Func<Store,CancellationToken,T> work,Action<T> finished)
- Preview · method · L184-L198 — void Preview()
- Commit · method · L199-L211 — void Commit(bool schedule)
