# src/Xuji.Desktop/BatchAuthorWindow.cs

- BatchAuthorWindow · class · L11-L168 — public sealed class BatchAuthorWindow : Window
- Row · class · L12-L12 — sealed record Row(int Group,string Provider,BatchFile File);
- CountProgress · class · L13-L15 — sealed class CountProgress(Action<int> report):IProgress<int>
- Report · method · L14-L14 — public void Report(int value)=>report(value);
- SavedFile · variable · L22-L22 — public string? SavedFile{get;private set;}
- Selected · variable · L36-L36 — SourceProvider? Selected=>source.SelectedItem as SourceProvider;
- Note · method · L38-L38 — static TextBlock Note(string name,string text="")=>new(){Name=name,Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
- ButtonFor · method · L39-L39 — static Button ButtonFor(string name,string title)=>new(){Name=name,Content=title,Padding=new Thickness(10,5,10,5)};
- Line · method · L40-L44 — static WrapPanel Line(params FrameworkElement[] controls)
- BatchAuthorWindow · method · L46-L92 — public BatchAuthorWindow(string show,int season,SourceProvider[] providers)
- ShowGroups · method · L93-L101 — void ShowGroups()
- JsonName · method · L102-L103 — static bool JsonName(string name)=>name.Length>5&&name.Trim()==name&&
- UpdateActions · method · L104-L116 — void UpdateActions()
- Run · method · L117-L129 — async void Run(Func<Task> action)
- AddGroup · method · L130-L159 — async Task AddGroup()
- Save · method · L160-L167 — async Task Save()
