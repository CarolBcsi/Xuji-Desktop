# src/Xuji.Desktop/CreatorEpisodeWindow.cs

- CreatorEpisodeTarget · class · L13-L62 — internal sealed record CreatorEpisodeTarget(NativeDetail Video,NativePost Post,string ShowId,int Subject,
- OnlineText · method · L15-L16 — internal static string OnlineText(NativeDetail video)=>!video.DescriptionReceived?"平台未返回简介字段，无法确认当前内容。":
- Index · method · L18-L54 — internal static Dictionary<long,CreatorEpisodeTarget> Index(long uid,CreatorDirectory directory,NativeDetail[] details,
- StillBound · method · L56-L61 — internal bool StillBound(Store db)
- CreatorEpisodeWindow · class · L64-L194 — internal sealed class CreatorEpisodeWindow:Window
- CreatorEpisodeWindow · method · L81-L130 — internal CreatorEpisodeWindow(CreatorEpisodeTarget target,Func<bool> current,
- CreateTermEditor · method · L131-L135 — internal CreatorTermWindow CreateTermEditor()
- Field · method · L136-L141 — static TextBox Field(string name)
- Card · method · L142-L146 — static Border Card(string label,TextBox field)
- State · method · L147-L154 — void State(string message,bool canCopy=false,bool canRetry=false)
- CheckCurrent · method · L155-L161 — bool CheckCurrent()
- RefreshAsync · method · L162-L188 — internal async Task RefreshAsync(bool saved=false)
- Copy · method · L189-L193 — void Copy()
