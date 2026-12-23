# src/Xuji.Core/FeedPauses.cs

- FeedPause · class · L3-L8 — public sealed record FeedPause(string Host,string Source,string Reason,DateTimeOffset Since,DateTimeOffset Until,
- Deadline · variable · L5-L5 — public string Deadline=>Until.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
- State · method · L6-L7 — public string State(DateTimeOffset now,long generation)=>now<Until?"冷却中":
- Store · class · L10-L95 — public sealed partial class Store
- InitFeedPauses · method · L11-L16 — void InitFeedPauses()=>Exec("""
- FeedPauses · method · L17-L25 — public List<FeedPause> FeedPauses()
- ReviewFeedPause · method · L29-L29 — public void ReviewFeedPause(FeedPause pause)=>ReviewFeedPause(pause,TimeProvider.System);
- ReviewFeedPause · method · L30-L40 — internal void ReviewFeedPause(FeedPause pause,TimeProvider clock)=>Atomic(()=>
- HoldNotice · method · L42-L42 — static FeedReport HoldNotice(string reason)=>new("blocked",reason,"",0,[]);
- BeginFeedVisit · method · L45-L58 — (string? Ticket,FeedReport? Refused) BeginFeedVisit(string host,string scope,TimeProvider clock,Action guard)=>Atomic<(string?,FeedReport?)>(()=>
- SuspendFeed · method · L60-L69 — FeedReport SuspendFeed(string host,string source,string scope,string reason,DateTimeOffset now,
- FeedVisitCurrent · method · L71-L74 — bool FeedVisitCurrent(string host,string? ticket)
- FeedConflict · class · L76-L76 — sealed class FeedConflict:Exception {}
- CommitFeedVisit · method · L77-L94 — FeedReport CommitFeedVisit(string host,string? ticket,string source,string show,int season,FeedReport report,
