# src/Xuji.Desktop/CreatorTitleWindow.cs

- CreatorTitleWindow · class · L10-L184 — public sealed class CreatorTitleWindow : Window
- ReturnToDraft · variable · L12-L12 — internal bool ReturnToDraft { get; init; }
- ChosenTitle · variable · L13-L13 — public string? ChosenTitle { get; private set; }
- ChosenCollection · variable · L14-L14 — public string ChosenCollection { get; private set; } = "";
- ChosenEpisode · variable · L15-L15 — public int ChosenEpisode { get; private set; }
- ChosenShow · variable · L16-L16 — public string ChosenShow { get; private set; } = "";
- Choice · class · L18-L22 — sealed record Choice(string Id, string Show, int Latest)
- Label · variable · L20-L21 — public string Label => $"{Show}    ·    合集 {Id}    ·    " +
- CreatorTitleWindow · method · L24-L31 — public CreatorTitleWindow(string initialCollection = "", string initialShow = "", int initialEpisode = 0)
- Build · method · L33-L183 — void Build(string initialCollection, string initialShow, int initialEpisode)
