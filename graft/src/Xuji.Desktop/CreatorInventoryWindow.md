# src/Xuji.Desktop/CreatorInventoryWindow.cs

- CreatorInventoryWindow · class · L11-L202 — public sealed class CreatorInventoryWindow : Window
- ReturnToPicker · variable · L13-L13 — internal bool ReturnToPicker { get; init; }
- ChosenFile · variable · L14-L14 — public string? ChosenFile { get; private set; }
- ChosenItem · variable · L15-L15 — public CreatorCandidate? ChosenItem { get; private set; }
- Entry · class · L16-L20 — sealed record Entry(CreatorCandidate Item)
- FileName · variable · L18-L18 — public string FileName => Path.GetFileName(Item.Path);
- Episode · variable · L19-L19 — public string Episode => Item.Episode > 0 ? Item.Episode.ToString() : "—";
- Note · method · L37-L37 — static TextBlock Note() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
- Action · method · L38-L39 — static Button Action(string id, string label) => new() { Name = "Inventory" + id, Content = label,
- CreatorInventoryWindow · method · L41-L116 — public CreatorInventoryWindow(string folder = "")
- Reload · method · L118-L155 — async Task Reload()
- ApplyFilter · method · L157-L169 — void ApplyFilter()
- Inspect · method · L171-L180 — void Inspect()
- UpdateActions · method · L182-L187 — void UpdateActions()
- UseFile · method · L189-L201 — void UseFile(bool openFolder)
