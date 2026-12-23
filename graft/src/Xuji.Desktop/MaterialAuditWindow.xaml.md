# src/Xuji.Desktop/MaterialAuditWindow.xaml.cs

- MaterialAuditWindow · class · L7-L149 — public partial class MaterialAuditWindow : Window
- ShowId · variable · L8-L8 — public string ShowId { get; }
- Result · variable · L9-L9 — public MaterialAudit? Result { get; private set; }
- Rows · variable · L10-L10 — public DataGrid Rows => LinesGrid;
- InitialCheck · variable · L11-L11 — public Task InitialCheck { get; }
- IsBusy · variable · L12-L12 — public bool IsBusy => reading != null || saving;
- MaterialAuditWindow · method · L18-L30 — public MaterialAuditWindow(string show)
- UpdateControls · method · L32-L39 — void UpdateControls()
- ReadAsync · method · L41-L84 — async Task ReadAsync(string prefix="")
- Reload · method · L86-L86 — async void Reload(object sender,RoutedEventArgs e)=>await ReadAsync();
- CancelAudit · method · L87-L92 — void CancelAudit(object sender,RoutedEventArgs e)
- FilterChanged · method · L94-L94 — void FilterChanged(object sender,SelectionChangedEventArgs e)=>BindLines();
- BindLines · method · L95-L107 — void BindLines()
- ShowEvidence · method · L109-L116 — void ShowEvidence(object sender,SelectionChangedEventArgs e)
- RequestPause · method · L118-L124 — void RequestPause(object sender,RoutedEventArgs e)
- AbortPause · method · L125-L125 — void AbortPause(object sender,RoutedEventArgs e)=>UpdateControls();
- ConfirmPause · method · L126-L147 — async void ConfirmPause(object sender,RoutedEventArgs e)
- Dismiss · method · L148-L148 — void Dismiss(object sender,RoutedEventArgs e)=>Close();
