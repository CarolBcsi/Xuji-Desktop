# src/Xuji.Core/HealthReport.cs

- ShelfHealth · class · L7-L32 — public sealed record ShelfHealth(long Id,string Show,int Season,string Title,string Source,string Provider,string Line,
- Revision · variable · L10-L10 — public string Revision{get;init;}="";
- Label · variable · L11-L11 — public string Label=>$"{Title} · S{Season}";
- Known · variable · L13-L13 — internal bool Known=>Result is "正常更新" or "无新增" or "已修复";
- Current · variable · L14-L14 — public string Current=>Known?Episodes.Length.ToString(CultureInfo.InvariantCulture):"未知";
- Previous · variable · L15-L15 — public string Previous=>Trusted==null&&Episodes.Length==0?"—":Episodes.Length.ToString(CultureInfo.InvariantCulture);
- Delta · variable · L16-L17 — public string Delta=>!Known||Added.Length==0?"—":string.Join("、",Added.Take(60))+
- Shanghai · method · L18-L19 — static string Shanghai(DateTimeOffset? value)=>value?.ToOffset(TimeSpan.FromHours(8))
- LastText · variable · L20-L20 — public string LastText=>Shanghai(Checked);
- TrustedText · variable · L21-L21 — public string TrustedText=>Shanghai(Trusted);
- NextText · variable · L22-L22 — public string NextText=>Shanghai(Next);
- Advice · variable · L23-L31 — public string Advice=>Result switch
- ShelfReport · class · L34-L45 — public sealed record ShelfReport(string Intent,long Generation,ShelfHealth[] Rows)
- ValidResult · method · L35-L35 — internal static bool ValidResult(string result)=>result is "正常更新" or "无新增" or "未检查" or "待复核" or "已修复";
- Filter · method · L36-L44 — public ShelfHealth[] Filter(string result,string query)
- Store · class · L47-L90 — public sealed partial class Store
- HealthCsvRow · method · L49-L56 — static string HealthCsvRow(ShelfHealth row)
- ExportHealth · method · L58-L89 — public static void ExportHealth(string path,ShelfHealth[] rows)
