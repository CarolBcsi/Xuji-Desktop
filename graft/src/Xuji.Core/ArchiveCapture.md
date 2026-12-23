# src/Xuji.Core/ArchiveCapture.cs

- CaptureVideo · class · L5-L5 — public sealed record CaptureVideo(long Aid,string Bvid,string SiteId,int Season,int Episode,string Collection,string State);
- CapturePage · class · L6-L6 — public sealed record CapturePage(string Account,DateTimeOffset Captured,int Page,int PageCount,int Total,CaptureVideo[] Videos);
- CaptureCollection · class · L7-L7 — public sealed record CaptureCollection(string Account,DateTimeOffset Captured,string Collection,string SiteId,int Season,int Count,long[] Members);
- CaptureAssessment · class · L8-L8 — public sealed record CaptureAssessment(bool Complete,string Message,int[] MissingPages,string[] MissingCollections,string? Manifest);
- ArchiveCapture · class · L12-L120 — public static class ArchiveCapture
- Id · method · L14-L15 — internal static bool Id(string value)=>value is {Length:>0 and <=16}&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&
- Site · method · L16-L16 — internal static bool Site(string value)=>value is {Length:>0 and <=64}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
- State · method · L17-L23 — internal static string? State(string state)=>state switch
- Evaluate · method · L24-L119 — public static CaptureAssessment Evaluate(string account,int collectionCount,CapturePage[] pages,
