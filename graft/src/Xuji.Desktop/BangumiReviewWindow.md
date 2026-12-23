# src/Xuji.Desktop/BangumiReviewWindow.cs

- BangumiReviewWindow · class · L8-L66 — internal sealed class BangumiReviewWindow:Window
- Choice · class · L9-L14 — sealed record Choice(BangumiProposal Proposal)
- Checked · variable · L10-L10 — public bool Checked {get;set;}
- Available · variable · L11-L11 — public bool Available=>Proposal.CanSelect;
- Chinese · variable · L12-L12 — public string Chinese=>System.Net.WebUtility.HtmlDecode(Proposal.Subject?.Chinese??"");
- Original · variable · L13-L13 — public string Original=>System.Net.WebUtility.HtmlDecode(Proposal.Subject?.Name??"");
- BangumiReviewWindow · method · L21-L65 — public BangumiReviewWindow()
