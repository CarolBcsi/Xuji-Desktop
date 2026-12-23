# src/Xuji.Desktop/CreatorVisual.cs

- CreatorVisual · class · L10-L103 — internal static class CreatorVisual
- Paint · method · L11-L13 — static SolidColorBrush Paint(byte r,byte g,byte b)
- WindowStyle · method · L19-L24 — internal static void WindowStyle(Window host)
- Icon · method · L25-L32 — internal static TextBlock Icon(string glyph,Brush? color=null,int size=16)
- Text · method · L33-L36 — internal static TextBlock Text(string value,Brush? brush=null,double size=13,bool strong=false)=>new()
- Card · method · L37-L40 — internal static Border Card(UIElement child,double padding=14,Brush? surface=null)=>new()
- Heading · method · L41-L49 — internal static DockPanel Heading(string glyph,string title,FrameworkElement? action=null)
- SetAction · method · L50-L62 — internal static void SetAction(Button action,bool available,bool dangerous=false)
- Terms · method · L63-L64 — internal static string[] Terms(string value)=>value.Split((char[]?)null,
- Search · method · L65-L78 — internal static Grid Search(TextBox input,string hint)
- HideEmpty · method · L79-L85 — internal static void HideEmpty(FrameworkElement target,DependencyProperty source)
- Table · method · L86-L102 — internal static Grid Table(DataGrid grid,string empty)
