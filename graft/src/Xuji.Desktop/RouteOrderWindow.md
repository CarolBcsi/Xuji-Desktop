# src/Xuji.Desktop/RouteOrderWindow.cs

- RouteOrderWindow · class · L10-L201 — public sealed class RouteOrderWindow : Window
- ButtonFor · method · L28-L29 — static Button ButtonFor(string key,string text)=>new(){Name="RouteOrder"+key,Content=text,
- Note · method · L30-L30 — static TextBlock Note(string key)=>new(){Name="RouteOrder"+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
- Table · method · L31-L34 — static DataGrid Table(string key)=>new(){Name="RouteOrder"+key,AutoGenerateColumns=false,
- Caption · class · L35-L39 — sealed class Caption(Func<RouteEpisode,string> format):IValueConverter
- Convert · method · L36-L37 — public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
- ConvertBack · method · L38-L38 — public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
- Column · method · L40-L48 — static void Column(DataGrid table,string title,int width,string path,Func<RouteEpisode,string>? format=null)
- RouteOrderWindow · method · L50-L110 — public RouteOrderWindow(RouteReview report)
- Present · method · L112-L112 — static bool Present(string? value)=>!string.IsNullOrWhiteSpace(value)&&value!="—";
- Impact · method · L113-L120 — static string Impact(RouteEpisode? old,RouteEpisode row)
- Move · method · L121-L129 — void Move(int step)
- InvalidatePlan · method · L130-L137 — void InvalidatePlan()
- Refresh · method · L138-L148 — void Refresh()
- Display · method · L149-L165 — void Display(RoutePlan result)
- Run · method · L166-L200 — async void Run(RoutePlan? commit)
