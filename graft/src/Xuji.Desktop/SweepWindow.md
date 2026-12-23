# src/Xuji.Desktop/SweepWindow.cs

- SweepWindow · class · L11-L223 — public sealed class SweepWindow : Window
- Btn · method · L30-L31 — static Button Btn(string key,string title)=>new(){Name="Sweep"+key,Content=title,Padding=new Thickness(11,5,11,5),
- Note · method · L32-L32 — static TextBlock Note(string key)=>new(){Name="Sweep"+key,Margin=new Thickness(0,4,0,4),TextWrapping=TextWrapping.Wrap};
- GridFor · method · L33-L35 — static DataGrid GridFor(string key)=>new(){Name="Sweep"+key,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
- Column · method · L36-L41 — static void Column(DataGrid grid,string title,string binding,int width)
- SweepWindow · method · L42-L118 — public SweepWindow(string show,int season,string? file=null)
- Reset · method · L119-L129 — void Reset()
- ClockChanged · method · L130-L130 — void ClockChanged(){confirm.IsChecked=false;UpdateActions();}
- ValidClock · method · L131-L132 — bool ValidClock(out TimeOnly slot)=>TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out slot)
- UpdateActions · method · L133-L149 — void UpdateActions()
- Cancel · method · L150-L153 — void Cancel()
- Execute · method · L154-L172 — async void Execute<T>(string message,Func<Store,CancellationToken,T> action,Action<T> done)
- CreateManifest · method · L173-L182 — void CreateManifest()
- Preview · method · L183-L208 — void Preview()
- Commit · method · L209-L222 — void Commit(bool schedule)
