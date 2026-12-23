# src/Xuji.Desktop/CreatorCutWindow.cs

- CreatorCutWindow · class · L11-L395 — public sealed class CreatorCutWindow:Window
- ReturnToPicker · variable · L12-L12 — internal bool ReturnToPicker {get;init;}
- FinishedFile · variable · L13-L13 — public string? FinishedFile {get;private set;}
- ShortTime · method · L40-L40 — static string ShortTime(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
- Named · method · L41-L41 — static void Named(FrameworkElement element,string label)=>System.Windows.Automation.AutomationProperties.SetName(element,label);
- Box · method · L44-L45 — static TextBox Box(string id)=>new(){Name="Cut"+id,Padding=new Thickness(5,4,5,4),
- Btn · method · L46-L47 — static Button Btn(string id,string title)=>new(){Name="Cut"+id,Content=title,
- Note · method · L48-L49 — static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5),
- CreatorCutWindow · method · L51-L218 — public CreatorCutWindow(string source="",string encoder="")
- SetRange · method · L219-L229 — void SetRange(bool trim,string first,string last)
- OpenLocation · method · L230-L237 — void OpenLocation(TextBox box)
- BeginProbe · method · L238-L278 — async void BeginProbe(bool force=false)
- ValidRange · method · L279-L292 — bool ValidRange(out double begin,out double stop,out string error)
- Reset · method · L293-L333 — void Reset()
- Controls · method · L334-L345 — void Controls()
- Cancel · method · L346-L349 — void Cancel()
- Render · method · L350-L384 — async Task Render()
- Use · method · L385-L394 — void Use(Button action)
