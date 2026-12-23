# src/Xuji.Core/ExistingOrder.cs

- ExistingOrderRow · class · L7-L9 — public sealed record ExistingOrderRow(long Id,string Title,string Status,string Current,string Desired,string Protection,string[] Entries)
- CanRepair · variable · L8-L8 — public bool CanRepair=>Status=="乱序"&&Protection=="";
- ExistingOrder · class · L11-L63 — public static class ExistingOrder
- Episode · method · L14-L18 — internal static int Episode(string title)
- Stem · method · L19-L19 — internal static string Stem(string title)=>NativeOrder.Labels.Replace(title.Normalize(NormalizationForm.FormKC),"").Trim();
- Special · method · L20-L20 — internal static bool Special(string title)=>DateOrSpecial.IsMatch(title.Normalize(NormalizationForm.FormKC));
- Audit · method · L22-L62 — public static ExistingOrderRow[] Audit(CreatorDirectory data,Store? db=null)
