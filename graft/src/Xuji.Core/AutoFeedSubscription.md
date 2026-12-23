# src/Xuji.Core/AutoFeedSubscription.cs

- AutoFeedSubscription · class · L4-L8 — public sealed record AutoFeedSubscription(string Show,int Season,string Source,string Url,bool Download,
- Label · variable · L6-L7 — public string Label=>$"{Show} S{Season} · {Source} · {(Url==""?"已撤销":Download?"同域下载":"只存链接")} · {Status}"+
- Store · class · L10-L155 — public sealed partial class Store
- InitAutoFeeds · method · L11-L17 — void InitAutoFeeds()=>Exec("""
- AutoFeeds · method · L18-L29 — public AutoFeedSubscription[] AutoFeeds(string? show=null)
- AutoBinding · method · L30-L30 — string AutoBinding(SourceCandidate hit)=>FeedKey(new{hit,subject=BangumiFor(hit.Show),provider=Provider(hit.Source).Profile});
- AutoBindingChoice · method · L31-L36 — SourceCandidate AutoBindingChoice(string show,int season,string source)
- SaveAutoFeed · method · L38-L39 — public void SaveAutoFeed(SourceCandidate hit,Uri url,bool allowPolling,bool allowDownload)=>
- SaveAutoFeedInTransaction · method · L40-L56 — bool SaveAutoFeedInTransaction(SourceCandidate hit,Uri url,bool allowPolling,bool allowDownload,Action? check)
- RevokeAutoFeed · method · L57-L66 — public void RevokeAutoFeed(AutoFeedSubscription expected)=>Atomic(()=>
- AutoFeedAllowed · method · L67-L75 — bool AutoFeedAllowed(SourceCandidate hit,FeedEntry entry,string revision,DateTimeOffset now)
- PollAutoFeed · method · L77-L154 — internal async Task<string?> PollAutoFeed((string Intent,long Generation) start,
