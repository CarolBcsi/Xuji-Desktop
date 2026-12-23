# src/Xuji.Desktop/InstallAuditWindow.cs

- InstallAuditWindow · class · L9-L100 — public sealed class InstallAuditWindow:Window
- Result · variable · L17-L17 — internal InstallCheck? Result{get;private set;}
- Busy · variable · L18-L18 — internal bool Busy=>pending!=null;
- Command · method · L22-L22 — static Button Command(string name)=>new(){Content=name,Padding=new Thickness(11,6,11,6),Margin=new Thickness(0,6,8,6)};
- Info · method · L23-L23 — static TextBlock Info(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
- InstallAuditWindow · method · L24-L24 — public InstallAuditWindow():this(AppContext.BaseDirectory,Store.InstalledVersion){}
- InstallAuditWindow · method · L25-L61 — internal InstallAuditWindow(string directory,string? installed)
- Filter · method · L62-L69 — void Filter()
- Inspect · method · L70-L99 — internal async Task Inspect(string? msi,bool export=false)
