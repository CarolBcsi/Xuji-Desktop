# src/Xuji.Desktop/BackupPanel.cs

- BackupPanel · class · L8-L67 — public sealed class BackupPanel : UserControl
- Root · variable · L9-L9 — static string Root=>Path.Combine(RuntimePaths.Data,"backups");
- BackupPanel · method · L14-L40 — public BackupPanel()
- Selected · method · L41-L47 — void Selected(bool restore)
- Run · method · L48-L62 — async void Run(Func<string> work,bool refresh=false)
- Describe · method · L63-L63 — static string Describe(BackupResult set)=>$"核验通过 · {set.Created.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n{set.Directory}\n\n"+string.Join("\n\n",set.Files.Select(Describe));
- Describe · method · L64-L66 — static string Describe(BackupFile file)=>$"{file.Name} · 完整性及外键通过 · {file.Bytes:N0} 字节\n"+
