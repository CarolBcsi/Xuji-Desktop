# src/Xuji.Desktop/CreatorOpenWindow.cs

- CreatorOpenWindow · class · L10-L127 — public sealed class CreatorOpenWindow : Window
- Secret · method · L23-L23 — static PasswordBox Secret(string key)=>new(){Name="Open"+key,Width=184,AllowDrop=false,Padding=new Thickness(6,4,6,4)};
- Button · method · L24-L24 — static Button Button(string key,string text)=>new(){Name="Open"+key,Content=text,Padding=new Thickness(12,5,12,5)};
- Note · method · L25-L25 — static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
- Line · method · L26-L35 — static WrapPanel Line(params object[] elements)
- CreatorOpenWindow · method · L37-L72 — public CreatorOpenWindow()
- ClearInput · method · L74-L74 — void ClearInput(){client.Clear();secret.Clear();access.Clear();}
- SetVideos · method · L75-L82 — void SetVideos(CreatorOpenVideo[] items)
- Filter · method · L83-L91 — void Filter()
- Busy · method · L92-L96 — void Busy(bool value)
- Read · method · L97-L126 — async Task Read()
