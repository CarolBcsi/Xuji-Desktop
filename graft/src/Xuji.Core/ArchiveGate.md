# src/Xuji.Core/ArchiveGate.cs

- ArchiveGateReport · class · L6-L6 — public sealed record ArchiveGateReport(string Verdict,string Reason,DateTimeOffset? Captured,ArchiveResult[] Rows);
- ArchiveGate · class · L8-L11 — public static class ArchiveGate
- Check · method · L9-L10 — public static ArchiveGateReport Check(string path,string account,string siteId,string collection,int season,int episode,DateTimeOffset now)=>
- ArchiveReconcile · class · L13-L71 — public static partial class ArchiveReconcile
- CheckDraftIdentity · method · L15-L25 — internal static ArchiveGateReport CheckDraftIdentity(string path,string account,string siteId,string collection,int season,int episode,DateTimeOffset now)
- CheckDraftDocument · method · L26-L70 — internal static ArchiveGateReport CheckDraftDocument(JsonElement root,string account,string siteId,string collection,int season,int episode,DateTimeOffset now)
