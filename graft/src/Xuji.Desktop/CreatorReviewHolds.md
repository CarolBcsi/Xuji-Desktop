# src/Xuji.Desktop/CreatorReviewHolds.cs

- CreatorWorkspace · class · L10-L244 — public sealed partial class CreatorWorkspace
- HoldScope · class · L11-L15 — sealed class HoldScope : IValueConverter
- Convert · method · L12-L13 — public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>
- ConvertBack · method · L14-L14 — public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
- HoldAction · method · L16-L20 — static Button HoldAction(string name,string title)
- OpenPostingHolds · method · L44-L47 — internal void OpenPostingHolds()
- ReviewAndHolds · method · L49-L126 — FrameworkElement ReviewAndHolds(FrameworkElement records)
- RefreshPostingHolds · method · L128-L135 — void RefreshPostingHolds(Store db,long uid)
- SetPostingHolds · method · L136-L142 — void SetPostingHolds(long uid,PostingHold[] rows)
- FilterPostingHolds · method · L143-L155 — void FilterPostingHolds()
- HoldBlock · method · L156-L166 — string HoldBlock()
- HoldName · method · L167-L167 — static string HoldName(PostingHold item)=>item.Episode==0?$"《{item.Title}》整部":$"《{item.Title}》第 {item.Episode} 集";
- UpdatePostingHoldControls · method · L168-L201 — void UpdatePostingHoldControls()
- RunPostingHold · method · L202-L243 — async Task RunPostingHold(bool resume,EpisodeSplit? split=null)
