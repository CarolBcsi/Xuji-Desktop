# src/Xuji.Desktop/WeekReceiveWindow.cs

- WeekReceiveWindow · class · L10-L209 — public sealed class WeekReceiveWindow:Window
- ButtonFor · method · L31-L31 — static Button ButtonFor(string key,string text)=>new(){Name="WeekReceive"+key,Content=text,Padding=new Thickness(10,5,10,5)};
- Note · method · L32-L32 — static TextBlock Note(string key)=>new(){Name="WeekReceive"+key,Margin=new Thickness(0,4,0,4),TextWrapping=TextWrapping.Wrap};
- Bar · method · L33-L41 — static WrapPanel Bar(params FrameworkElement[] elements)
- WeekReceiveWindow · method · L42-L100 — public WeekReceiveWindow(WeekSheet sheet,WeekRow[] selected)
- Picks · method · L102-L102 — WeekReceiptLine[] Picks()=>rows.SelectedItems.Cast<WeekReceiptLine>().ToArray();
- Controls · method · L103-L121 — void Controls()
- Reset · method · L122-L127 — void Reset(string message)
- Reload · method · L128-L145 — async void Reload()
- Filter · method · L146-L175 — async void Filter()
- Open · method · L176-L185 — void Open(bool register)
- Export · method · L186-L208 — async Task Export()
