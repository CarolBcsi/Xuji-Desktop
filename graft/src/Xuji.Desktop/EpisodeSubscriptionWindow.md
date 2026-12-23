# src/Xuji.Desktop/EpisodeSubscriptionWindow.cs

- EpisodeSubscriptionWindow · class · L10-L217 — public sealed class EpisodeSubscriptionWindow:Window
- Btn · method · L37-L38 — static Button Btn(string key,string text)=>new(){Name="Sub45"+key,Content=text,
- Note · method · L39-L39 — static TextBlock Note(string key)=>new(){Name="Sub45"+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
- Caption · class · L40-L44 — sealed class Caption(Func<SubscriptionRow,string> format):IValueConverter
- Convert · method · L41-L42 — public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
- ConvertBack · method · L43-L43 — public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
- Column · method · L45-L52 — void Column(string title,int width,Func<SubscriptionRow,string> format)
- EpisodeSubscriptionWindow · method · L54-L111 — public EpisodeSubscriptionWindow(string show,int season)
- Buttons · method · L113-L124 — void Buttons()
- SetDraft · method · L125-L129 — void SetDraft(string choice,string text)
- UseSelection · method · L130-L141 — void UseSelection(string choice)
- Filter · method · L142-L150 — void Filter()
- InvalidatePreview · method · L151-L158 — void InvalidatePreview()
- Run · method · L159-L170 — async void Run(Func<CancellationToken,Task> action)
- Reload · method · L171-L186 — async Task Reload(CancellationToken token)
- Preview · method · L187-L203 — async Task Preview(CancellationToken token)
- Save · method · L204-L216 — async Task Save(SubscriptionPlan approved,CancellationToken token)
