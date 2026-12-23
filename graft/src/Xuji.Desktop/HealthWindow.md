# src/Xuji.Desktop/HealthWindow.cs

- HealthWindow · class · L9-L182 — public sealed class HealthWindow : Window
- ButtonFor · method · L25-L25 — static Button ButtonFor(string name,string caption)=>new(){Name="Health"+name,Content=caption,Padding=new Thickness(12,5,12,5)};
- Note · method · L26-L26 — static TextBlock Note(string name)=>new(){Name="Health"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
- Line · method · L27-L35 — static WrapPanel Line(params FrameworkElement[] fields)
- HealthWindow · method · L36-L83 — public HealthWindow()
- Controls · method · L85-L102 — void Controls()
- Filter · method · L104-L131 — async void Filter()
- Refresh · method · L133-L142 — async Task Refresh()
- Repair · method · L144-L164 — async Task Repair()
- Export · method · L166-L181 — async Task Export()
