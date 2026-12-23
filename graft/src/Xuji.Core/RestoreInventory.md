# src/Xuji.Core/RestoreInventory.cs

- RestoreInventoryRow · class · L5-L5 — public sealed record RestoreInventoryRow(string Kind,string State,long Count,string Advice,bool Review);
- RestoreInventory · class · L8-L150 — public static class RestoreInventory
- Bucket · class · L9-L9 — readonly record struct Bucket(string Code,string Label,bool Review=true);
- Read · method · L11-L45 — public static RestoreInventoryRow[] Read(string snapshot,CancellationToken token=default)
- Main · method · L47-L149 — static void Main(SqliteConnection db,BackupFile file,DateTimeOffset created,List<RestoreInventoryRow> rows,CancellationToken token)
