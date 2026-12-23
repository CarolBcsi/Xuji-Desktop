# src/Xuji.Core/MigrationAudit.cs

- AuditLedger · class · L5-L5 — public sealed record AuditLedger(string Kind,string Coverage,int Source,int Target,int Matched,int SourceOnly,int TargetOnly,int Conflicts,int Orphans);
- AuditCrosscheck · class · L6-L6 — public sealed record AuditCrosscheck(string Group,int Expected,int Stored,int Matched,int Missing,int Unanchored,int Conflict,int TargetOnly);
- AuditLocalScope · class · L7-L9 — public sealed record AuditLocalScope(int Jobs,int Intakes,int Renders,int LocalSubmissions,int SimulatedAccepted)
- Status · variable · L8-L8 — public string Status=>"已停机，任务与模拟回执独立统计。历史记录不作为平台受理、授权或执行指令。";
- MigrationAuditSummary · class · L10-L16 — public sealed record MigrationAuditSummary(string Fingerprint,int Files,int MissingFiles,int SourceShows,int TargetShows,
- Format · variable · L14-L14 — public string Format=>"Xuji.MigrationAudit.1";
- Scope · variable · L15-L15 — public string Scope=>"只读差异快照，不作验收签收。孤儿单列且可能与差异重叠。未覆盖不推断为零。";
- MigrationAuditReport · class · L17-L20 — public sealed record MigrationAuditReport(MigrationAuditSummary Summary,
- Fingerprint · variable · L19-L19 — public string Fingerprint=>Summary.Fingerprint;
- Store · class · L22-L198 — public sealed partial class Store
- AuditMigration · method · L30-L164 — public MigrationAuditReport AuditMigration(string directory,CancellationToken token=default)
- ExportMigrationAudit · method · L166-L197 — public string ExportMigrationAudit(string directory,string outputDirectory,string fingerprint,CancellationToken token=default)
