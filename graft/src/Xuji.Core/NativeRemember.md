# src/Xuji.Core/NativeRemember.cs

- ICreatorProfile · interface · L9-L12 — internal interface ICreatorProfile
- ProtectAndSave · method · L10-L10 — void ProtectAndSave(byte[] payload);
- OpenProtected · method · L11-L11 — byte[] OpenProtected();
- NativeCreator · class · L13-L66 — public sealed partial class NativeCreator
- PersistentEntry · class · L14-L14 — sealed record PersistentEntry(string Name,string Value,DateTime ExpiresUtc,bool HttpOnly);
- LocalSignIn · class · L15-L15 — sealed record LocalSignIn(int Format,long Owner,DateTime SavedUtc,PersistentEntry[] Entries);
- Expired · method · L17-L17 — static InvalidDataException Expired()=>new("登录已失效，已停止任务。需要时请重新扫码。"){Data={[expiredKey]=true}};
- NeedsLogin · method · L18-L18 — internal static bool NeedsLogin(Exception error)=>error.Data.Contains(expiredKey);
- Recognized · method · L19-L19 — static bool Recognized(string key)=>key is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid";
- Remember · method · L20-L37 — internal bool Remember(ICreatorProfile profile)
- RestoreRemembered · method · L38-L65 — internal async Task<NativeIdentity> RestoreRemembered(ICreatorProfile profile,CancellationToken ct)
