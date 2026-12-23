# src/Xuji.Core/WeekReceiving.cs

- WeekReceiptLine · class · L6-L10 — public sealed record WeekReceiptLine(string Show,int Season,string Title,int Episode,string Provider,string Line,
- Label · variable · L8-L8 — public string Label=>$"{Title} · S{Season}";
- Action · variable · L9-L9 — public string Action=>Eligible?"可投递":Review?"待核对":"不可投递";
- WeekReceiving · class · L12-L28 — public sealed record WeekReceiving(WeekSheet Sheet,WeekRow[] Selected,WeekReceiptLine[] Rows,string Stamp)
- Filter · method · L13-L27 — public WeekReceiptLine[] Filter(string group,string query)
- WeekArrival · class · L30-L32 — public sealed record WeekArrival(WeekReceiptLine Row,bool Present)
- Status · variable · L31-L31 — public string Status=>Present?"已见":"待投递";
- WeekEnrollment · class · L33-L33 — public sealed record WeekEnrollment(WeekReceiving Board,WeekArrival[] Items,string Folder,string Tail,string TailHash,string Stamp);
- Store · class · L35-L59 — public sealed partial class Store
- ExportWeekReceipt · method · L37-L58 — public static void ExportWeekReceipt(string path,WeekReceiptLine[] rows)
