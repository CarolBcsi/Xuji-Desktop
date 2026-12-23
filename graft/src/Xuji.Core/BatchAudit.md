# src/Xuji.Core/BatchAudit.cs

- BatchAudit · class · L8-L72 — public static class BatchAudit
- Time · method · L10-L10 — static string Time(DateTimeOffset? value)=>value?.ToString("O",CultureInfo.InvariantCulture)??"";
- Number · method · L11-L11 — static string Number(long value)=>value.ToString(CultureInfo.InvariantCulture);
- Digest · method · L12-L12 — static bool Digest(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
- Rows · method · L14-L38 — static string[] Rows(BatchHistory batch)
- SaveNew · method · L40-L71 — public static void SaveNew(string file,BatchHistory batch)
