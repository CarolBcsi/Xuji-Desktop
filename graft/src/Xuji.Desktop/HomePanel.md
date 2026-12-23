# src/Xuji.Desktop/HomePanel.cs

- HomePanel · class · L11-L301 — public sealed class HomePanel : UserControl
- BrushOf · method · L13-L16 — static SolidColorBrush BrushOf(string color)
- Text · method · L20-L23 — static TextBlock Text(string value,int size=14,Brush? color=null,bool strong=false)=>new()
- Glyph · method · L24-L27 — static TextBlock Glyph(string key,Brush color,int size=17)
- SetCompact · method · L48-L57 — internal void SetCompact(bool compact,bool spacious)
- SizeArt · method · L58-L65 — void SizeArt()
- Configure · method · L66-L81 — internal void Configure(DeskOptions settings,DeskPalette palette)
- Link · method · L83-L91 — Button Link(string page,UIElement content,Brush? fill=null)
- Target · method · L92-L101 — static void Target(Button button,string page)
- Guide · method · L102-L111 — Button Guide(string icon,string title,string tip,string page)
- Metric · method · L112-L126 — Button Metric(string label,string icon,TextBlock count,string page,string shade,string color)
- Illustration · method · L127-L145 — static FrameworkElement Illustration(DeskPalette? palette=null)
- HomePanel · method · L146-L212 — public HomePanel()
- Refresh · method · L213-L291 — internal void Refresh(Store store,CreatorWorkspace? studio)
- LocalState · method · L292-L300 — static string LocalState(Store store)
