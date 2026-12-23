# src/Xuji.Core/JapanSeason.cs

- JapanOrigin · enum · L7-L7 — public enum JapanOrigin { Unknown, Japan, Other }
- Store · class · L9-L27 — public sealed partial class Store
- TrackJapanSeason · method · L10-L26 — public string TrackJapanSeason(JapanSeasonCandidate row,int year,int quarter)
- JapanSeasonCandidate · class · L29-L36 — public sealed record JapanSeasonCandidate(BangumiEntry Entry,int Type,string Date,string Format,
- Id · variable · L31-L31 — public int Id=>Entry.Id;
- Title · variable · L32-L32 — public string Title=>Entry.Chinese==""?Entry.Name:Entry.Chinese;
- IsJapan · variable · L33-L33 — public bool IsJapan=>Origin==JapanOrigin.Japan;
- Status · variable · L34-L34 — public string Status=>Origin switch{JapanOrigin.Japan=>"日本",JapanOrigin.Other=>"非日本",_=>"产地待核"};
- Url · variable · L35-L35 — public string Url=>$"https://bgm.tv/subject/{Id}";
- JapanSeason · class · L39-L130 — public static partial class JapanSeason
- Quarter · method · L40-L43 — public static (int Year,int Quarter) Quarter(DateTimeOffset now)
- NormalizePlace · method · L56-L62 — static string NormalizePlace(string text)=>text.Trim() switch
- Text · method · L63-L64 — static string Text(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&
- Values · method · L65-L71 — static IEnumerable<string> Values(JsonElement value)
- Weekday · method · L72-L78 — static int Weekday(string name)
- Parse · method · L79-L129 — internal static JapanSeasonCandidate Parse(JsonElement obj,int expectedId=0,int expectedType=0)
