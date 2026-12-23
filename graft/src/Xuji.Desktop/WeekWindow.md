# src/Xuji.Desktop/WeekWindow.cs

- WeekWindow · class · L9-L228 — public sealed class WeekWindow : Window
- Note · method · L33-L33 — static TextBlock Note(string name)=>new(){Name="Week"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
- ButtonFor · method · L34-L34 — static Button ButtonFor(string key,string text)=>new(){Name="Week"+key,Content=text,Padding=new Thickness(12,5,12,5)};
- Line · method · L35-L43 — static WrapPanel Line(params FrameworkElement[] controls)
- WeekWindow · method · L44-L126 — public WeekWindow(int season=1)
- Pick · method · L128-L128 — WeekRow[] Pick()=>rows.SelectedItems.Cast<WeekRow>().ToArray();
- Buttons · method · L129-L151 — void Buttons()
- InvalidateSheet · method · L153-L156 — void InvalidateSheet(string message)
- Filter · method · L157-L179 — async void Filter(string? message=null)
- Change · method · L181-L187 — void Change(bool revoke)
- Open · method · L188-L197 — void Open(bool multiple,bool subscriptions=false)
- Refresh · method · L198-L227 — async void Refresh(Func<Store,CancellationToken,string>? change=null)
