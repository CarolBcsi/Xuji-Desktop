# src/Xuji.Desktop/WeekIntakeHistoryWindow.cs

- WeekIntakeHistoryWindow · class · L8-L136 — public sealed class WeekIntakeHistoryWindow:Window
- ButtonFor · method · L24-L24 — static Button ButtonFor(string key,string text)=>new(){Name=Prefix+key,Content=text,Padding=new Thickness(12,5,12,5)};
- Note · method · L25-L25 — static TextBlock Note(string key)=>new(){Name=Prefix+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
- Table · method · L26-L41 — static DataGrid Table(string key,params (string Header,string Field,int Width)[] fields)
- WeekIntakeHistoryWindow · method · L43-L88 — public WeekIntakeHistoryWindow()
- Controls · method · L90-L97 — void Controls()
- ShowBatch · method · L98-L108 — void ShowBatch()
- Reload · method · L109-L135 — async Task Reload(WeekIntakeBatch? revoke=null)
