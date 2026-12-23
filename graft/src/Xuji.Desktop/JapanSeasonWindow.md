# src/Xuji.Desktop/JapanSeasonWindow.cs

- JapanSeasonWindow · class · L8-L130 — internal sealed class JapanSeasonWindow:Window
- SavedId · variable · L23-L23 — internal int SavedId{get;private set;}
- SavedShow · variable · L24-L24 — internal string? SavedShow{get;private set;}
- Result · variable · L25-L25 — internal string Result{get;private set;}="";
- JapanSeasonWindow · method · L26-L67 — internal JapanSeasonWindow(Func<int,int,IProgress<string>,CancellationToken,Task<JapanSeasonCandidate[]>>? query=null)
- Fetch · method · L68-L89 — async Task Fetch()
- Filter · method · L90-L101 — void Filter()
- Selected · method · L102-L103 — JapanSeasonCandidate[] Selected()=>list.SelectedItems.OfType<JapanSeasonCandidate>()
- Selection · method · L104-L111 — void Selection()
- Apply · method · L112-L129 — void Apply()
