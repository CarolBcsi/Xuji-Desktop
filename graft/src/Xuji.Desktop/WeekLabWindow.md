# src/Xuji.Desktop/WeekLabWindow.cs

- WeekLabWindow · class · L14-L218 — public sealed class WeekLabWindow:Window
- WorkerPath · variable · L34-L40 — public string WorkerPath
- Label · method · L41-L41 — static TextBlock Label(string name)=>new(){Name="WeekLab"+name,TextWrapping=TextWrapping.Wrap};
- ButtonFor · method · L42-L43 — static Button ButtonFor(string key,string label)=>new(){Name="WeekLab"+key,Content=label,
- Choice · method · L44-L45 — static CheckBox Choice(string key,string label)=>new(){Name="WeekLab"+key,IsChecked=false,
- WeekLabWindow · method · L47-L105 — public WeekLabWindow()
- ReadDefault · method · L109-L121 — static string ReadDefault()
- Issue · method · L123-L130 — string? Issue()
- Reset · method · L131-L136 — void Reset()
- Controls · method · L137-L150 — void Controls()
- Pick · method · L151-L158 — void Pick()
- Cancel · method · L159-L163 — void Cancel()
- Run · method · L164-L196 — async Task Run()
- OpenFolder · method · L197-L203 — void OpenFolder()
- Export · method · L204-L217 — async Task Export()
