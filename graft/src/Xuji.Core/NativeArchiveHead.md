# src/Xuji.Core/NativeArchiveHead.cs

- ArchiveRefreshRequiredException · class · L5-L9 — internal sealed class ArchiveRefreshRequiredException(Exception? cause=null,string context=""):
- Explanation · variable · L8-L8 — internal string Explanation {get;}=context;
- NativeCreator · class · L11-L169 — public sealed partial class NativeCreator
- HeadPages · method · L12-L12 — static int HeadPages(int oldCount,int growth)=>Math.Max(1,(growth+Math.Min(20,oldCount)+49)/50);
- ReadForArchiveGuard · method · L13-L19 — static async Task<T> ReadForArchiveGuard<T>(Func<Task<T>> fetch)
- RecheckContinuousArchives · method · L21-L75 — internal static async Task RecheckContinuousArchives(CreatorDirectory directory,
- RecheckArchiveHead · method · L79-L146 — internal static async Task<DirectoryVideo[]> RecheckArchiveHead(CreatorDirectory directory,
- OrdinaryReviewProgress · method · L148-L168 — static bool OrdinaryReviewProgress(DirectoryVideo? before,DirectoryVideo now)
