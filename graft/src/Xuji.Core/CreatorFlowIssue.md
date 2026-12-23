# src/Xuji.Core/CreatorFlowIssue.cs

- CreatorFlowIssue · class · L8-L67 — internal sealed record CreatorFlowIssue(string Stage,int Subject=0,int Episode=0)
- Where · variable · L9-L9 — internal string Where=>Stage+(Subject>0?$" · Bangumi {Subject}":"")+(Episode>0?$" · 第 {Episode} 集":"");
- Code · method · L10-L18 — internal string Code(Exception error)=>error switch
- Explain · method · L19-L48 — internal string Explain(Exception error)
- Details · method · L49-L66 — internal string Details(Exception error)
- Store · class · L68-L82 — public sealed partial class Store
- NoteFocusedFallback · method · L69-L69 — internal void NoteFocusedFallback(string reason)=>Event("NATIVE_FOCUSED_REFRESH",reason);
- NoteFocusedRead · method · L70-L71 — internal void NoteFocusedRead(int checkedPosts,int pending,int groups,int uploading)=>
- NoteReviewPreparation · method · L72-L79 — internal void NoteReviewPreparation(NativeReview row,string state)
- RecordCreatorIssue · method · L80-L81 — internal void RecordCreatorIssue(CreatorFlowIssue step,Exception error,bool deferred)=>
