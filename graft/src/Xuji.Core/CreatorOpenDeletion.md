# src/Xuji.Core/CreatorOpenDeletion.cs

- CreatorOpenClient · class · L7-L174 — public static partial class CreatorOpenClient
- DeleteLockedAsync · method · L10-L12 — internal static Task<string[]> DeleteLockedAsync(string clientId,string appSecret,string accessToken,
- DeleteSelectedAsync · method · L13-L15 — internal static Task<string[]> DeleteSelectedAsync(string clientId,string appSecret,string accessToken,
- CheckLockedOffline · method · L17-L21 — internal static Task<string[]> CheckLockedOffline(HttpMessageHandler mock,ArchiveRemoval[] targets,long uid,
- RemoveBatch · method · L23-L85 — static async Task<string[]> RemoveBatch(string clientId,string appSecret,string accessToken,ArchiveRemoval[] targets,
- LockLabel · method · L86-L87 — static bool LockLabel(string text)=>text.Trim().TrimEnd('。') is "已锁定" or "锁定" or "被锁定" or "已被锁定"
- SameState · method · L88-L102 — static bool SameState(NativeArchiveItem row,int? state,string status)
- InspectOpenRows · method · L106-L145 — static void InspectOpenRows(byte[] bytes,long uid,Dictionary<string,NativeArchiveItem> expected,HashSet<string>? verified)
- ListHandler · class · L146-L173 — sealed partial class ListHandler
- Remove · method · L147-L172 — internal async Task<string> Remove(string resource,Action sending,CancellationToken ct)
