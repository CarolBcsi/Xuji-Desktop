# src/Xuji.Desktop/CreatorReviewFlow.cs

- CreatorWorkspace · class · L10-L224 — public sealed partial class CreatorWorkspace
- ReviewTailLabel · class · L11-L20 — sealed class ReviewTailLabel : IValueConverter
- Reset · method · L13-L13 — public void Reset()=>labels.Clear();
- Convert · method · L14-L18 — public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)
- ConvertBack · method · L19-L19 — public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
- SourceLocked · method · L23-L23 — static bool SourceLocked(NativeReview row)=>row.RestartAid>0||row.Action==NativeReview.ReplacedAction;
- ReviewTab · method · L26-L75 — FrameworkElement ReviewTab()
- UpdateReviews · method · L76-L83 — void UpdateReviews(Store db,long uid)
- ResolveReviewTail · method · L84-L84 — static string ResolveReviewTail(string name)=>name.Length==0?"":AutoTailSettings.ReviewTail(name);
- RenderNextReview · method · L85-L96 — internal async Task RenderNextReview(CancellationToken ct)
- RenderNextReview · method · L98-L131 — internal async Task<bool> RenderNextReview(CancellationToken ct,long uid,IReadOnlySet<(long Collection,int Episode)> allowed)
- ReviewAction · method · L132-L223 — async Task ReviewAction(string action)
