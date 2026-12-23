# src/Xuji.Core/NativeMembershipWork.cs

- NativeMembershipWork · class · L6-L49 — internal sealed record NativeMembershipWork(int Format,NativeMembershipItem Item,long Section,string Title,
- Identity · variable · L8-L8 — public string Identity {get;init;}="";
- Fingerprint · method · L9-L12 — internal static string Fingerprint(CreatorDirectory data,long collection,long[] members)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
- Pending · method · L13-L18 — internal static NativeMembershipWork[] Pending(string database,long uid)
- Completed · method · L19-L31 — internal static bool Completed(string database,NativeMembershipItem item,CreatorDirectory data)
- PathFor · method · L32-L32 — internal static string PathFor(string database,long uid,long collection)=>Path.GetFullPath(database)+$".order-{uid}-{collection}.pending";
- Read · method · L33-L40 — internal static NativeMembershipWork? Read(string path)
- Save · method · L41-L48 — internal void Save(string path,bool create)
- NativeCreator · class · L51-L135 — public sealed partial class NativeCreator
- ReconcileMembership · method · L54-L134 — internal async Task<string> ReconcileMembership(string database,NativeMembershipItem requested,NativeAutoSlot grant,CancellationToken ct)
