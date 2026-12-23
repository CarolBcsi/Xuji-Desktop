# src/Xuji.Core/RestoreReceipts.cs

- RestoreReceiptRow · class · L7-L7 — public sealed record RestoreReceiptRow(string Code,long Count,string Advice,bool Review);
- RestoreReceipts · class · L9-L216 — public static class RestoreReceipts
- Local · class · L11-L12 — sealed record Local(string Attempt,string Account,string Show,int Season,int Episode,string Version,
- Remote · class · L13-L13 — sealed record Remote(string Attempt,string Account,long Id,string At);
- ReadTable · method · L17-L38 — static List<T> ReadTable<T>(BackupCompare.Pinned pin,int side,string table,string columns,
- Stamp · method · L40-L41 — static bool Stamp(string value,out DateTimeOffset date)=>DateTimeOffset.TryParseExact(value,"O",
- Read · method · L43-L54 — public static RestoreReceiptRow[] Read(string snapshot,CancellationToken token=default)
- Compare · method · L56-L215 — static RestoreReceiptRow[] Compare(BackupCompare.Pinned pin,CancellationToken token)
