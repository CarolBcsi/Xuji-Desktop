# src/Xuji.Core/SeasonDesk.cs

- DeskMetric · class · L3-L3 — public sealed record DeskMetric(string Name,int Count,int Highest);
- DeskRow · class · L4-L16 — public sealed record DeskRow(int Episode,SourceRoute? Route,int Options,bool Listed,string Gap,
- Provider · variable · L7-L7 — public string Provider=>Route?.Provider??"—";
- Line · variable · L8-L8 — public string Line=>Route?.Line is {Length:>0} line?line+" · "+Route.OriginalLabel:"—";
- Retry · variable · L9-L9 — public string Retry=>RetryAt?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"—";
- Receipt · variable · L10-L10 — public string Receipt=>CanMirror?"投递 / 镜像":CanReceive?"投递":"—";
- Origin · variable · L11-L11 — public string Origin{get;init;}="—";
- Position · variable · L12-L12 — public string Position{get;init;}="—";
- Active · variable · L13-L13 — public bool Active{get;init;}
- Subscribed · variable · L14-L14 — public bool Subscribed{get;init;}=true;
- SubscriptionLabel · variable · L15-L15 — public string SubscriptionLabel=>Subscribed?"追踪":"仅观察";
- DeskReport · class · L17-L29 — public sealed record DeskReport(string Show,int Season,string Title,string Intent,long Generation,string Status,
- Matches · method · L19-L21 — internal bool Matches(DeskReport other)=>
- Filter · method · L22-L28 — public DeskRow[] Filter(string kind,int? episode=null)=>Rows.Where(r=>
- Store · class · L31-L201 — public sealed partial class Store
- ReadDesk · method · L34-L41 — public DeskReport ReadDesk(string show,int season)
- ProjectDesk · method · L43-L187 — DeskReport ProjectDesk(string show,int season,DateTimeOffset now)
- DeskSelection · method · L189-L200 — public SourceRoute[] DeskSelection(DeskReport preview,int[] episodes,bool mirror)
