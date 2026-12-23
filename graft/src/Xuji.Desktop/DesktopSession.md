# src/Xuji.Desktop/DesktopSession.cs

- DesktopInstance · class · L8-L28 — internal sealed class DesktopInstance:IDisposable
- IsPrimary · variable · L12-L12 — public bool IsPrimary {get;}
- DifferentBuild · variable · L13-L13 — public bool DifferentBuild {get;}
- VersionLabel · variable · L14-L14 — internal static string VersionLabel=>typeof(DesktopInstance).Assembly.GetName().Version?.ToString(3)??"本地构建";
- DesktopInstance · method · L15-L26 — public DesktopInstance(string database,Action restore)
- Dispose · method · L27-L27 — public void Dispose(){registration?.Unregister(null);build?.Dispose();activate.Dispose();}
- MainWindow · class · L29-L183 — public partial class MainWindow
- InitializeWorkerRecovery · method · L35-L38 — void InitializeWorkerRecovery(bool resume)
- SuspendWorkerChecks · method · L39-L42 — void SuspendWorkerChecks()
- ResumeWorkerChecks · method · L43-L49 — void ResumeWorkerChecks()
- CheckWorkerRecovery · method · L50-L80 — async void CheckWorkerRecovery()
- TrayActive · variable · L83-L83 — internal bool TrayActive=>tray?.Visible==true;
- RestoreDesktop · method · L84-L91 — internal void RestoreDesktop()
- AllowSessionExit · method · L92-L92 — internal void AllowSessionExit()=>exiting=true;
- OnClosing · method · L93-L114 — protected override void OnClosing(CancelEventArgs e)
- OnClosed · method · L115-L122 — protected override void OnClosed(EventArgs e)
- StopDesktop · method · L123-L158 — async Task StopDesktop(bool quit)
- StartDesktop · method · L159-L182 — async Task StartDesktop(string command)
