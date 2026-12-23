# src/Xuji.Desktop/App.xaml.cs

- App · class · L10-L103 — public partial class App : Application
- LocalStart · variable · L13-L13 — internal bool LocalStart {get;private set;}
- OpenCreator · variable · L14-L14 — internal bool OpenCreator {get;private set;}
- OnExit · method · L15-L15 — protected override void OnExit(ExitEventArgs e){session?.Dispose();base.OnExit(e);}
- OnSessionEnding · method · L16-L18 — protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
- OnStartup · method · L19-L102 — protected override void OnStartup(StartupEventArgs e)
