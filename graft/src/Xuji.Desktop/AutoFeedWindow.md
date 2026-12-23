# src/Xuji.Desktop/AutoFeedWindow.cs

- AutoFeedWindow · class · L9-L143 — public sealed class AutoFeedWindow : Window
- Note · method · L24-L25 — static TextBlock Note(string id,string value="")=>new(){Name=id,Text=value,TextWrapping=TextWrapping.Wrap,
- ActionButton · method · L26-L27 — static Button ActionButton(string id,string value)=>new(){Name="AutoFeed"+id,Content=value,
- AutoFeedWindow · method · L29-L58 — public AutoFeedWindow(string show,int season)
- UpdateControls · method · L60-L67 — void UpdateControls()
- LocalTail · method · L68-L72 — static string LocalTail(string path)
- PickTail · method · L73-L84 — void PickTail()
- Preview · method · L85-L115 — async Task Preview()
- Cancel · method · L116-L120 — void Cancel()
- Prepare · method · L121-L142 — async Task Prepare()
