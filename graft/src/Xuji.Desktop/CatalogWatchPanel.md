# src/Xuji.Desktop/CatalogWatchPanel.cs

- CatalogWatchPanel · class · L14-L245 — public sealed class CatalogWatchPanel : UserControl
- Stamp · method · L44-L44 — static string Stamp(DateTimeOffset? at)=>at?.ToLocalTime().ToString("MM-dd HH:mm:ss",CultureInfo.InvariantCulture)??"—";
- LocalStamp · class · L45-L48 — sealed class LocalStamp:IValueConverter
- Convert · method · L46-L46 — public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is DateTimeOffset at?Stamp(at):"—";
- ConvertBack · method · L47-L47 — public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
- CatalogWatchPanel · method · L50-L121 — public CatalogWatchPanel()
- SetFolder · method · L123-L137 — public void SetFolder(string path)
- Note · method · L138-L138 — void Note(string text,bool issue=false){status.Text=text;status.Foreground=issue?Warning:Muted;}
- StartBlock · method · L139-L151 — string? StartBlock()
- Buttons · method · L152-L162 — void Buttons()
- ShowSelected · method · L163-L172 — void ShowSelected()
- Display · method · L174-L194 — void Display(CatalogWatch[] current,long? activeGeneration,bool allowed,long? preferred=null)
- Read · method · L195-L201 — static (CatalogWatch[] Rows,long? Generation,bool Allowed) Read(Store store)
- RefreshAsync · method · L202-L214 — async Task RefreshAsync()
- Change · method · L215-L244 — async Task Change(string action)
