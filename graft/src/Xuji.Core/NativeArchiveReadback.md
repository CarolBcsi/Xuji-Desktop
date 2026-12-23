# src/Xuji.Core/NativeArchiveReadback.cs

- NativeArchiveReadback · class · L5-L11 — internal sealed record NativeArchiveReadback(long Uid,long Aid,string Bvid,string Title,int State,string Status,string Explanation,
- Affected · variable · L7-L8 — public bool Affected=>NativeReview.TrafficAffected(State,Status)&&
- Normal · variable · L9-L10 — public bool Normal=>State==0&&Status is "开放浏览" or "已开放浏览"&&!Pending&&
- NativeCreator · class · L12-L41 — public sealed partial class NativeCreator
- ParseOwnArchive · method · L13-L30 — internal static NativeArchiveReadback ParseOwnArchive(JsonElement data,long uid,NativePost post)
- ReadOwnArchiveAsync · method · L32-L40 — internal async Task<NativeArchiveReadback> ReadOwnArchiveAsync(NativePost post,CancellationToken ct)
