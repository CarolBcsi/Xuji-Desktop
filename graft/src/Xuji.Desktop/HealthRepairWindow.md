# src/Xuji.Desktop/HealthRepairWindow.cs

- HealthRepairWindow · class · L9-L142 — public sealed class HealthRepairWindow:Window
- Difference · class · L10-L10 — sealed record Difference(int Episode,string Before,string After,string Change);
- Note · method · L25-L26 — static TextBlock Note(string name)=>new(){Name="HealthRepair"+name,TextWrapping=TextWrapping.Wrap,
- ActionButton · method · L27-L28 — static Button ActionButton(string name,string caption)=>new(){Name="HealthRepair"+name,
- HealthRepairWindow · method · L30-L65 — public HealthRepairWindow(ShelfHealth row)
- Controls · method · L67-L73 — void Controls()
- Clear · method · L74-L78 — void Clear()
- Cancel · method · L79-L82 — void Cancel()
- Compare · method · L83-L89 — Difference[] Compare(ShelfRepair plan)
- Run · method · L90-L141 — async void Run(ShelfRepair? commit)
