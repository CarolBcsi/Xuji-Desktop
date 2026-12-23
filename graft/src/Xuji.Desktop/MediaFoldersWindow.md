# src/Xuji.Desktop/MediaFoldersWindow.cs

- MainWindow · class · L11-L22 — public partial class MainWindow
- OpenMediaFolders · method · L12-L21 — void OpenMediaFolders(object sender,RoutedEventArgs args)
- MediaFoldersWindow · class · L24-L118 — internal sealed class MediaFoldersWindow:Window
- Saved · variable · L31-L31 — internal bool Saved{get;private set;}
- Edit · method · L33-L41 — internal static bool Edit(Window owner,Store db,TextBlock status)
- MediaFoldersWindow · method · L43-L97 — internal MediaFoldersWindow(Store store)
- Value · method · L98-L98 — MediaFolders Value()=>new(download.Text.Trim(),output.Text.Trim());
- Browse · method · L99-L106 — void Browse(TextBox box,string label)
- Save · method · L107-L113 — void Save()
- Error · method · L114-L117 — void Error(Exception ex)
