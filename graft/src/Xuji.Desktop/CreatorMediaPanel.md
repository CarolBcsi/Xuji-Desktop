# src/Xuji.Desktop/CreatorMediaPanel.cs

- CreatorMediaPanel · class · L13-L203 — public sealed class CreatorMediaPanel : UserControl
- ActionButton · method · L28-L29 — static Button ActionButton(string id,string text)=>new(){Name="CreatorMedia"+id,Content=text,
- Note · method · L30-L30 — static TextBlock Note()=>new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,3)};
- CreatorMediaPanel · method · L32-L69 — public CreatorMediaPanel()
- Controls · method · L70-L79 — void Controls()
- Reset · method · L80-L88 — internal void Reset()
- Validate · method · L89-L96 — static string Validate(string file)
- Verified · method · L97-L98 — internal string? Verified(CreatorQueueItem item)=>work==null&&pin!=null&&selected==item.File&&digest.Text.Length==64&&
- PrepareQueueItem · method · L99-L103 — internal async Task PrepareQueueItem(CreatorQueueItem item)
- Inspect · method · L104-L133 — async Task Inspect(string file)
- Use · method · L134-L148 — void Use(bool clipboard)
- ReadMovie · method · L151-L202 — static string ReadMovie(Stream input,CancellationToken token)
