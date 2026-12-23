# src/Xuji.Desktop/ResumePanel.cs

- ResumePanel · class · L8-L83 — public sealed class ResumePanel:UserControl
- View · variable · L17-L17 — internal ResumeView? View {get;private set;}
- WorkerPath · variable · L18-L18 — internal string WorkerPath {get;set;}=Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");
- Busy · variable · L19-L19 — internal bool Busy{get;private set;}
- ResumePanel · method · L20-L49 — public ResumePanel()
- Load · method · L50-L74 — public async Task Load(bool record)
- Filter · method · L75-L82 — void Filter()
