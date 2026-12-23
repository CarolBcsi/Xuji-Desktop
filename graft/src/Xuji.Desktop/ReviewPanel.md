# src/Xuji.Desktop/ReviewPanel.cs

- ReviewPanel · class · L7-L133 — public sealed class ReviewPanel : UserControl
- ReceiptLabel · method · L24-L24 — static string ReceiptLabel(SubmissionRow x)=>$"{x.Show} · S{x.Season}E{x.Episode} · {x.Bvid} · {x.Version}";
- Label · method · L25-L25 — static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
- WithStore · method · L26-L29 — void WithStore(Action<Store> work)
- ReviewPanel · method · L30-L85 — public ReviewPanel()
- Reload · method · L86-L95 — void Reload(Store db)
- Selected · variable · L96-L96 — SubmissionRow? Selected=>receipts.ElementAtOrDefault(receipt.SelectedIndex);
- Earlier · method · L97-L97 — List<SubmissionRow> Earlier(SubmissionRow row)=>receipts.TakeWhile(x=>x!=row).Where(x=>ReviewPolicy.SameEpisode(x,row)).TakeLast(1).ToList();
- SelectReceipt · method · L98-L107 — void SelectReceipt()
- Matching · method · L108-L108 — IEnumerable<ReviewEvent> Matching()=>history.Where(x=>x.Evidence.Reason.Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)).Reverse();
- Filter · method · L109-L109 — void Filter()=>audit.ItemsSource=Matching().ToList();
- PreviewBatch · method · L110-L120 — void PreviewBatch(Store db)
- Evaluate · method · L121-L132 — void Evaluate(Store db,bool save)
