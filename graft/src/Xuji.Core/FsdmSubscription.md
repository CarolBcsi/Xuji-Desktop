# src/Xuji.Core/FsdmSubscription.cs

- FsdmFeedTarget · class · L4-L7 — public sealed record FsdmFeedTarget(SourceCandidate Hit,int Subject,bool CanDownload,string Host,
- RequiresBinding · variable · L6-L6 — public bool RequiresBinding=>!Hit.Bound;
- Store · class · L9-L108 — public sealed partial class Store
- FsdmSubscriptionTarget · method · L10-L14 — public FsdmFeedTarget FsdmSubscriptionTarget(string show,int subject)
- CurrentFsdmTarget · method · L15-L45 — FsdmFeedTarget CurrentFsdmTarget(string show,int subject)
- MigratedFsdmTarget · method · L46-L78 — SourceCandidate MigratedFsdmTarget(ShowRow owner,BangumiEntry entry,int season,SourceCandidate[] candidates)
- SaveFsdmSubscription · method · L79-L80 — public void SaveFsdmSubscription(FsdmFeedTarget expected,string address,bool polling,bool download,bool replace,
- SaveFsdmInTransaction · method · L81-L107 — bool SaveFsdmInTransaction(FsdmFeedTarget expected,string address,bool polling,bool download,bool replace,bool confirmLegacyBinding)
