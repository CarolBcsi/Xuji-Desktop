# src/Xuji.Core/MigrationStore.cs

- Store · class · L5-L168 — public sealed partial class Store
- MigrationTable · method · L6-L9 — bool MigrationTable(string name)
- MigrationHistory · method · L10-L17 — public List<MigrationEntry> MigrationHistory()
- PreviewMigration · method · L18-L18 — public MigrationReport PreviewMigration(string directory,CancellationToken token=default)=>RunMigration(directory,null,token);
- CommitMigration · method · L19-L22 — public MigrationReport CommitMigration(string directory,string fingerprint,CancellationToken token=default)
- RunMigration · method · L23-L167 — MigrationReport RunMigration(string directory,string? expected,CancellationToken token)
