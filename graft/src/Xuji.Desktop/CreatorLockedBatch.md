# src/Xuji.Desktop/CreatorLockedBatch.cs

- RemovalMode · enum · L9-L9 — internal enum RemovalMode { Cancel, Native, OpenPlatform, Manual }
- RemovalApproval · class · L11-L15 — internal sealed class RemovalApproval:IDisposable
- Dispose · method · L14-L14 — public void Dispose(){ClientId=AppSecret=AccessToken="";}
- CreatorWorkspace · class · L17-L167 — public sealed partial class CreatorWorkspace
- ExactLockedBatch · method · L19-L25 — internal static bool ExactLockedBatch(ArchiveRemoval[] targets,long uid,CreatorDirectory? directory)
- ReviewLockedAsync · method · L27-L85 — internal async Task<RemovalApproval> ReviewLockedAsync(string description,int count,CancellationToken ct,bool locked=true)
- ProcessLockedAsync · method · L87-L91 — internal static async Task<string[]> ProcessLockedAsync(ArchiveRemoval[] targets,long uid,CreatorDirectory directory,
- ProcessSelectedAsync · method · L93-L115 — internal static async Task<string[]> ProcessSelectedAsync(ArchiveRemoval[] targets,long uid,CreatorDirectory directory,
- ExecuteLockedAsync · method · L117-L166 — async Task ExecuteLockedAsync(RemovalApproval approval,ArchiveRemoval[] targets,NativeCreator active,
