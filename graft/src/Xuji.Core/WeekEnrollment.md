# src/Xuji.Core/WeekEnrollment.cs

- Store · class · L4-L138 — public sealed partial class Store
- WeekProjection · class · L7-L7 — sealed record WeekProjection(WeekReceiving Board,Dictionary<(string,int),SourceRoute> Routes);
- ReadWeekProjection · method · L8-L42 — WeekProjection ReadWeekProjection(WeekSheet sheet,WeekRow[] selected,CancellationToken token)
- ReadWeekReceiving · method · L43-L48 — public WeekReceiving ReadWeekReceiving(WeekSheet sheet,WeekRow[] selected,CancellationToken token=default)
- HashEnding · method · L49-L59 — static string HashEnding(FileStream stream,CancellationToken token)
- InspectWeekEnrollment · method · L60-L88 — (WeekEnrollment Preview,WeekProjection Projection) InspectWeekEnrollment(WeekReceiving board,WeekReceiptLine[] lines,
- PreviewWeekEnrollment · method · L89-L98 — public WeekEnrollment PreviewWeekEnrollment(WeekReceiving board,WeekReceiptLine[] lines,string folder,string tail,CancellationToken token=default)
- EnrollWeek · method · L99-L137 — public long[] EnrollWeek(WeekEnrollment preview,string[] bindShows,CancellationToken token=default)
