# src/Xuji.Core/CreatorReasons.cs

- CreatorReason · class · L6-L11 — public sealed record CreatorReason(long Id,string Batch,string Account,long Aid,string Bvid,string SiteId,
- Page · variable · L8-L8 — public int Page{get;init;}
- Captured · variable · L9-L9 — public DateTimeOffset Captured{get;init;}
- StateLabel · variable · L10-L10 — public string StateLabel=>State switch{"-2"=>"退回","-50"=>"仅自见","-4"=>"锁定",_=>"待核对"};
- Store · class · L13-L120 — public sealed partial class Store
- CreatorReasonText · method · L20-L28 — static string CreatorReasonText(string? input)
- CreatorAdvice · method · L29-L35 — static string CreatorAdvice(string text,bool ambiguous)
- RecordCreatorReason · method · L39-L103 — public CreatorReason RecordCreatorReason(CaptureSession expected,long aid,string bvid,string reason)
- CreatorReasons · method · L105-L119 — public CreatorReason[] CreatorReasons(string account)
