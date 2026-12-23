# src/Xuji.Desktop/SweepAuthorWindow.cs

- SweepAuthorWindow · class · L12-L175 — public sealed class SweepAuthorWindow : Window
- SavedFile · variable · L17-L17 — public string? SavedFile{get;private set;}
- Note · method · L28-L28 — static TextBlock Note(string key,string text="")=>new(){Name=key==""?"":"SweepAuthor"+key,Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
- Field · method · L29-L29 — static TextBox Field(string key)=>new(){Name="SweepAuthor"+key,Padding=new Thickness(5,3,5,3)};
- ActionButton · method · L30-L30 — static Button ActionButton(string key,string title)=>new(){Name="SweepAuthor"+key,Content=title,Padding=new Thickness(10,5,10,5)};
- Row · method · L31-L35 — static WrapPanel Row(params FrameworkElement[] parts)
- PathRow · method · L36-L43 — static DockPanel PathRow(string label,TextBox box,Button button)
- SweepAuthorWindow · method · L45-L91 — public SweepAuthorWindow(SourceProvider[] providers,int subject,int season)
- Pick · method · L93-L99 — void Pick(TextBox target)
- ClearFields · method · L100-L102 — void ClearFields()
- Refresh · method · L103-L108 — void Refresh()
- UpdateActions · method · L109-L122 — void UpdateActions()
- Run · method · L123-L134 — async void Run(Func<Task> action)
- Unquote · method · L135-L138 — static string Unquote(string text)
- ReadFiles · method · L139-L142 — static void ReadFiles(string directory,SweepInput item)
- Add · method · L143-L162 — async Task Add()
- Save · method · L163-L174 — async Task Save()
