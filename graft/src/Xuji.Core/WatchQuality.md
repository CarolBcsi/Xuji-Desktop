# src/Xuji.Core/WatchQuality.cs

- Store · class · L6-L179 — public sealed partial class Store
- WatchChange · enum · L7-L7 — enum WatchChange { None, Upgrade, Recover }
- MatchesWatch · method · L8-L14 — static bool MatchesWatch(WatchReceipt saved,string show,int season,int episode,int subject)=>
- WatchOutputStatus · method · L20-L47 — string? WatchOutputStatus(WatchReceipt saved,ShowRow owner)
- NeedsWatchUpgrade · method · L51-L52 — async Task<bool> NeedsWatchUpgrade(WatchReceipt saved,CancellationToken ct)=>
- WatchChangeFor · method · L53-L73 — async Task<WatchChange> WatchChangeFor(WatchReceipt saved,CancellationToken ct)
- CanRecoverWatch · method · L77-L131 — bool CanRecoverWatch(WatchReceipt saved,ShowRow owner,MediaFolders paths,CancellationToken ct)
- UpgradeWatch · method · L133-L178 — async Task UpgradeWatch(WatchReceipt prior,WatchReceipt next,string staged,string encoder,Action guard,CancellationToken ct)
