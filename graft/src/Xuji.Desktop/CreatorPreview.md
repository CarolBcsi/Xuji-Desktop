# src/Xuji.Desktop/CreatorPreview.cs

- CreatorPreview · class · L10-L85 — public sealed class CreatorPreview : Window
- InitialCheck · variable · L19-L19 — public Task<string[]>? InitialCheck{get;private set;}
- CreatorPreview · method · L20-L20 — public CreatorPreview(PostDraft draft):this(draft,CancellationToken.None){}
- CreatorPreview · method · L21-L67 — public CreatorPreview(PostDraft draft,CancellationToken cancellation)
- SingleLine · method · L68-L68 — static string SingleLine(string value)=>value.Replace("\r","").Replace("\n","");
- RequestClose · method · L69-L71 — void RequestClose()
- Start · method · L72-L75 — async Task<string[]> Start()
- ReadBack · method · L76-L84 — public Task<string[]> ReadBack()
