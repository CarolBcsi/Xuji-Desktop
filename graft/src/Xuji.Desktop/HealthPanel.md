# src/Xuji.Desktop/HealthPanel.cs

- MainWindow · class · L8-L85 — public partial class MainWindow
- InspectInstallation · method · L9-L9 — void InspectInstallation(object sender,RoutedEventArgs e)=>new InstallAuditWindow{Owner=this}.ShowDialog();
- DiagnoseMedia · method · L10-L10 — void DiagnoseMedia(object sender,RoutedEventArgs e)=>new ToolCheckWindow{Owner=this}.ShowDialog();
- CheckWorkspace · method · L14-L37 — internal static List<HealthItem> CheckWorkspace(string? legacy,string? encoder)
- CheckLegacy · method · L38-L41 — void CheckLegacy(object sender,RoutedEventArgs e)
- PickEncoder · method · L42-L46 — string? PickEncoder()
- SetTools · method · L47-L49 — void SetTools(object sender,RoutedEventArgs e)
- ClearTools · method · L50-L52 — void ClearTools(object sender,RoutedEventArgs e)
- InspectTools · method · L53-L84 — async void InspectTools(object sender,RoutedEventArgs e)
