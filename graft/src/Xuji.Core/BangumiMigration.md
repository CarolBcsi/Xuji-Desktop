# src/Xuji.Core/BangumiMigration.cs

- BangumiWatchRow · class · L5-L6 — public sealed record BangumiWatchRow(int Subject,string Name,string Show,bool Tracking,
- Store · class · L8-L105 — public sealed partial class Store
- BangumiWatchlist · method · L9-L14 — public BangumiWatchRow[] BangumiWatchlist(bool bindExact=false)
- WatchIdentity · class · L17-L17 — sealed record WatchIdentity(string[] Keys,int Season,int Year,int Part,bool Conflict);
- WatchNames · method · L18-L28 — static WatchIdentity WatchNames(IEnumerable<string> names,int year=0)
- ProjectBangumiWatchlist · method · L30-L104 — BangumiWatchRow[] ProjectBangumiWatchlist(bool apply)
