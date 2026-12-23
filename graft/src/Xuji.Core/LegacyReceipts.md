# src/Xuji.Core/LegacyReceipts.cs

- LegacyReceipt · class · L9-L10 — public sealed record LegacyReceipt(long Aid,string Bvid,string Title,string Show,int Episode,long? Collection=null,
- LegacyReceiptRow · class · L12-L24 — public sealed record LegacyReceiptRow(long Aid,string Bvid,string Title,string Show,int? Episode,long? Collection,
- Evidence · variable · L14-L14 — public string Evidence=>Candidates.Length==0?"本地原片证据不足":$"待核原片候选 {Candidates.Length} 份";
- Matches · method · L15-L23 — public bool Matches(string filter,string query)
- LegacyReceipts · class · L26-L149 — public static class LegacyReceipts
- Id · method · L34-L34 — static bool Id(long n)=>n is >0 and <=9007199254740991;
- Safe · method · L35-L36 — static bool Safe(string text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=512&&!text.Any(char.IsControl)&&
- Validate · method · L37-L45 — static void Validate(LegacyReceipt[] rows)
- Read · method · L46-L52 — public static LegacyReceipt[] Read(string file)
- Project · method · L55-L79 — public static void Project(Stream pipeline,Stream destination)
- Export · method · L81-L82 — public static void Export(Stream target,DateTimeOffset captured,IEnumerable<LegacyReceiptRow> rows)=>
- Number · method · L84-L87 — static int? Number(string title)
- Compare · method · L89-L147 — public static LegacyReceiptRow[] Compare(CreatorDirectory data,ShowRow[] library,LegacyReceipt[] receipts,
- Aliases · method · L148-L148 — static string[] Aliases(ShowRow owner)=>[owner.Site,owner.Local,..Store.AliasNames(owner.Aliases),..Store.AliasNames(owner.Aliases,"localAliases")];
