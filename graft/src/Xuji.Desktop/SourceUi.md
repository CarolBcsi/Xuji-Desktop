# src/Xuji.Desktop/SourceUi.cs

- SourceUi · class · L11-L144 — internal static class SourceUi
- Paint · method · L12-L14 — static Brush Paint(byte r,byte g,byte b)
- HasAccent · variable · L18-L18 — static bool HasAccent=>Application.Current?.TryFindResource("Workspace.Teal") is Brush;
- AccentText · method · L19-L22 — internal static void AccentText(TextBlock text)
- Primary · method · L23-L36 — internal static void Primary(Button button)
- Toggle · method · L73-L75 — internal static void Toggle(FrameworkElementFactory box)
- Icon · method · L76-L82 — internal static TextBlock Icon(string glyph,int size=16)
- Heading · method · L83-L90 — internal static FrameworkElement Heading(string glyph,string title,UIElement? badge=null)
- Card · method · L91-L95 — internal static Border Card(UIElement child,bool padded=true)=>new()
- Search · method · L96-L109 — internal static FrameworkElement Search(TextBox box,string prompt)
- List · method · L110-L134 — internal static FrameworkElement List(DataGrid table,string empty)
- More · method · L135-L139 — internal static Expander More(string title,params UIElement[] groups)
- Dialog · method · L140-L143 — internal static void Dialog(Window owner)
