# src/Xuji.Core/RouteReview.cs

- RouteSource · class · L5-L6 — public sealed record RouteSource(string Id,string Name,string Family,int Position,bool Enabled,bool Pinned,
- RouteEpisode · class · L7-L11 — public sealed record RouteEpisode(int Episode,string Source,string Provider,string Line,string Attachment,
- HasAttachment · variable · L10-L10 — public bool HasAttachment=>!string.IsNullOrWhiteSpace(Attachment)&&Attachment!="—";
- RouteChoice · class · L12-L13 — public sealed record RouteChoice(int Position,string Source,string Provider,string Line,string Access,
- RouteReview · class · L14-L31 — public sealed record RouteReview(string Show,int Season,string Title,string Intent,long Generation,
- EditionLabel · variable · L17-L17 — public string EditionLabel{get;init;}="字幕不限";
- Filter · method · L18-L30 — public RouteEpisode[] Filter(string group,int? episode=null)
- RoutePlan · class · L32-L32 — public sealed record RoutePlan(RouteReview Previous,RouteReview Proposed,string[] Order,string Pin,string Stamp);
- Store · class · L34-L60 — public sealed partial class Store
- ExportRouteReview · method · L36-L59 — public static void ExportRouteReview(string path,RouteReview report)
