# src/Xuji.Desktop/CreatorMatchedRemoval.cs

- ArchiveRemovalWindow · class · L10-L254 — internal sealed partial class ArchiveRemovalWindow
- Pending · method · L12-L12 — static InvalidDataException Pending(string reason)=>new(reason+ManualHint);
- CanMatch · method · L14-L22 — internal static bool CanMatch(ArchiveRemoval target)
- RemoveMatchedAsync · method · L24-L85 — internal static async Task RemoveMatchedAsync(CreatorWorkspace owner,ArchiveRemoval target,Action guard,CancellationToken ct)
- RunMatchedPageAsync · method · L89-L112 — internal static async Task RunMatchedPageAsync(Func<string,Task<string>> invoke,Action guard,CancellationToken ct)
- MatchedPageScript · method · L129-L253 — internal static string MatchedPageScript(ArchiveRemoval target,string key,string phase,bool edit=false)
