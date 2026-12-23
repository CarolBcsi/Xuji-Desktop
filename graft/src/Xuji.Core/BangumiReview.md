# src/Xuji.Core/BangumiReview.cs

- BangumiHint · class · L5-L6 — internal sealed record BangumiHint(string Show,string ExpectedTitle,int Subject,string Name,string Chinese,int Year,
- BangumiProposal · class · L7-L11 — internal sealed record BangumiProposal(ShowRow Owner,BangumiEntry? Subject,string Basis,string Numbers)
- CanSelect · variable · L8-L8 — public bool CanSelect=>Subject!=null;
- Display · variable · L9-L9 — public string Display=>Subject==null?"—":$"{Subject.Chinese}  /  {Subject.Name}";
- Switches · variable · L10-L10 — public string Switches=>!Owner.Tracking?"未追踪":!Owner.Download?"追踪":!Owner.Upload?"追踪、下载":"追踪、下载、投稿";
- Store · class · L13-L85 — public sealed partial class Store
- ReadHints · method · L15-L28 — static BangumiHint[] ReadHints(string folder)
- Compatible · method · L30-L36 — static bool Compatible(ShowRow show,BangumiEntry entry)
- PendingBangumi · method · L38-L68 — internal BangumiProposal[] PendingBangumi(string? directory=null)
- AcceptBangumi · method · L70-L84 — internal int AcceptBangumi(IReadOnlyList<BangumiProposal> chosen,string? directory=null)=>Atomic(()=>
