# src/Xuji.Desktop/TrackingDifferenceWindow.cs

- TrackingDifferenceWindow · class · L10-L171 — internal sealed class TrackingDifferenceWindow : Window
- ActionKind · enum · L28-L28 — enum ActionKind { Local, Inspect, Receive }
- LocalFolder · method · L29-L30 — static bool LocalFolder(string? value)=>!string.IsNullOrWhiteSpace(value)&&Path.IsPathFullyQualified(value)&&
- Button · method · L31-L31 — static Button Button(string label)=>new(){Content=label,Padding=new Thickness(12,6,12,6),Margin=new Thickness(4,0,0,0)};
- Note · method · L32-L33 — static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,6,6,6),
- TrackingDifferenceWindow · method · L34-L98 — public TrackingDifferenceWindow()
- Filter · method · L100-L113 — void Filter()
- Load · method · L115-L170 — async Task Load(ActionKind action)
