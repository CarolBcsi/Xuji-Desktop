# src/Xuji.Desktop/PlaybackLineWindow.cs

- PlaybackLineWindow · class · L10-L144 — internal sealed class PlaybackLineWindow:Window
- SourceItem · class · L11-L11 — sealed record SourceItem(string Id,string Title);
- Entry · class · L12-L12 — sealed record Entry(string Provider,string Line,string Reason);
- Saved · variable · L24-L24 — internal bool Saved{get;private set;}
- PlaybackLineWindow · method · L26-L124 — internal PlaybackLineWindow(Store db,string? initialSource=null,Func<string,string>? display=null)
- Refresh · method · L125-L131 — void Refresh(int selection,string message)
- Edit · method · L132-L143 — void Edit(bool add)
