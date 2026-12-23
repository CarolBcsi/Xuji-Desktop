# src/Xuji.Core/EpisodeSubscription.cs

- SubscriptionRow · class · L2-L2 — public sealed record SubscriptionRow(int Episode,string Provider,string Gap,string Origin,bool Included,bool Before,bool Changed,bool Received,bool Review,bool CanReceive,string Next);
- SubscriptionSheet · class · L3-L3 — public sealed record SubscriptionSheet(string Show,int Season,string Title,string Intent,long Generation,EpisodeRule Rule,SubscriptionRow[] Rows,string Stamp);
- SubscriptionPlan · class · L4-L4 — public sealed record SubscriptionPlan(SubscriptionSheet Previous,SubscriptionSheet Proposed,string Stamp);
- Store · class · L6-L95 — public sealed partial class Store
- Subscription · method · L9-L21 — public EpisodeRule Subscription(string show,int season)
- ReceptionRule · method · L24-L27 — internal EpisodeRule ReceptionRule(string show,int season)
- SubscribedEpisodes · method · L28-L36 — Func<string,int,int,bool> SubscribedEpisodes()
- SubscriptionRevision · method · L37-L42 — long SubscriptionRevision(string show,int season)
- ReadSubscription · method · L43-L60 — public SubscriptionSheet ReadSubscription(string show,int season,CancellationToken token=default)
- PreviewSubscription · method · L61-L75 — public SubscriptionPlan PreviewSubscription(SubscriptionSheet report,string mode,string expression,CancellationToken token=default)
- ApplySubscription · method · L76-L94 — public void ApplySubscription(SubscriptionPlan plan,CancellationToken token=default)=>Atomic(()=>
