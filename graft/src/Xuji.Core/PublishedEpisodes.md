# src/Xuji.Core/PublishedEpisodes.cs

- Store · class · L5-L93 — public sealed partial class Store
- BoundSubjects · method · L6-L16 — internal Dictionary<string,int> BoundSubjects()
- PublicIndex · class · L19-L21 — sealed record PublicIndex(object Session,string Database,long Uid,CreatorDirectory Directory,
- ClearPublished · method · L24-L27 — internal static void ClearPublished(object session)
- IndexPublished · method · L28-L60 — internal void IndexPublished(object session,long uid,CreatorDirectory directory)
- IndexRepairPlan · method · L61-L74 — internal void IndexRepairPlan(object session,long uid,CreatorDirectory directory,NativeRepairItem[] items)
- CurrentPublicIndex · method · L75-L80 — PublicIndex? CurrentPublicIndex()
- ReadRepair · method · L81-L87 — internal NativeRepairItem? ReadRepair(string show,int season,int episode)
- ReadVerifiedPublished · method · L88-L92 — internal bool ReadVerifiedPublished(string show,int season,int episode)
