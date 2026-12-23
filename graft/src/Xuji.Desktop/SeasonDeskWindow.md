# src/Xuji.Desktop/SeasonDeskWindow.cs

- SeasonDeskWindow · class · L11-L225 — public sealed class SeasonDeskWindow:Window
- Note · method · L34-L34 — static TextBlock Note(string name)=>new(){Name="Desk"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
- Btn · method · L35-L35 — static Button Btn(string key,string label)=>new(){Name="Desk"+key,Content=label,Padding=new Thickness(10,5,10,5)};
- Table · method · L36-L49 — static DataGrid Table(string name,params (string Header,string Field,int Width)[] fields)
- Line · method · L50-L56 — static WrapPanel Line(params FrameworkElement[] elements)
- SeasonDeskWindow · method · L57-L110 — public SeasonDeskWindow(string show,int season)
- Single · variable · L111-L111 — DeskRow? Single=>rows.SelectedItems.Count==1?rows.SelectedItem as DeskRow:null;
- Buttons · method · L112-L124 — void Buttons()
- Run · method · L125-L137 — async void Run(Func<CancellationToken,Task> operation,bool hashing=false)
- RefreshDesk · method · L138-L149 — async Task RefreshDesk(CancellationToken token)
- FilterRows · method · L150-L164 — void FilterRows()
- SelectionChanged · method · L165-L182 — async void SelectionChanged()
- ShowAndRefresh · method · L183-L187 — async Task ShowAndRefresh(Window dialog,CancellationToken token)
- OpenBatch · method · L188-L196 — void OpenBatch(bool useMirror)
- Play · method · L197-L212 — void Play(bool rendered)
- Export · method · L213-L224 — void Export()
