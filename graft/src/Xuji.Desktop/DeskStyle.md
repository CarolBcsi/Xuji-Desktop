# src/Xuji.Desktop/DeskStyle.cs

- DeskPalette · class · L9-L22 — internal sealed record DeskPalette(string Name,string Accent,string Ink,string Surface,string Active,string Canvas,string Glow)
- Parse · method · L17-L17 — internal static Color Parse(string value)=>(Color)ColorConverter.ConvertFromString(value);
- Paint · method · L18-L21 — internal static SolidColorBrush Paint(string value,byte alpha=255)
- MainWindow · class · L24-L142 — public partial class MainWindow
- PageName · method · L31-L31 — static string PageName(string key)=>MenuPages.First(x=>x.Key==key).Label;
- DeskError · method · L32-L33 — static bool DeskError(Exception e)=>e is System.IO.IOException or System.IO.InvalidDataException or
- LoadDesk · method · L34-L47 — void LoadDesk()
- OpenPage · method · L48-L51 — void OpenPage(string key)
- ApplyDesk · method · L52-L70 — void ApplyDesk(bool backdrop)
- SaveDesk · method · L71-L83 — bool SaveDesk(DeskOptions value)
- Appearance · method · L84-L89 — void Appearance(object sender,RoutedEventArgs e)
- UpdatePin · method · L90-L97 — void UpdatePin()
- TogglePin · method · L98-L108 — void TogglePin(object sender,RoutedEventArgs e)
- MarkVisit · method · L109-L118 — void MarkVisit()
- StepPage · method · L119-L125 — void StepPage(int delta)
- PreviousPage · method · L126-L126 — void PreviousPage(object sender,RoutedEventArgs e)=>StepPage(-1);
- NextPage · method · L127-L127 — void NextPage(object sender,RoutedEventArgs e)=>StepPage(1);
- DeskKeys · method · L128-L141 — void DeskKeys(KeyEventArgs e)
