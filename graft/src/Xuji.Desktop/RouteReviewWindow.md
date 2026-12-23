# src/Xuji.Desktop/RouteReviewWindow.cs

- RouteReviewWindow · class · L10-L209 — public sealed class RouteReviewWindow:Window
- Note · method · L33-L34 — static TextBlock Note(string key)=>new(){Name="RouteReview"+key,TextWrapping=TextWrapping.Wrap,
- Btn · method · L35-L36 — static Button Btn(string key,string label)=>new(){Name="RouteReview"+key,Content=label,
- YesNo · class · L37-L41 — sealed class YesNo:IValueConverter
- Convert · method · L38-L39 — public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
- ConvertBack · method · L40-L40 — public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
- Table · method · L42-L55 — static DataGrid Table(string key,params (string Header,string Field,int Width)[] columns)
- RouteReviewWindow · method · L57-L110 — public RouteReviewWindow(string show,int season)
- Buttons · method · L112-L119 — void Buttons()
- Run · method · L120-L127 — async void Run(Func<CancellationToken,Task> work)
- Read · method · L128-L131 — Task<RouteReview> Read(CancellationToken token)=>Task.Run(()=>
- Time · method · L132-L132 — static string Time(DateTimeOffset? value)=>value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"未记录";
- Permission · method · L133-L133 — static string Permission(bool enabled)=>enabled?"允许":"未允许";
- RefreshReport · method · L134-L147 — async Task RefreshReport(CancellationToken token)
- FilterRows · method · L148-L161 — void FilterRows()
- Explain · method · L162-L182 — async void Explain()
- ChangeOrder · method · L183-L193 — async Task ChangeOrder(CancellationToken token)
- ExportReport · method · L194-L208 — async Task ExportReport(CancellationToken token)
