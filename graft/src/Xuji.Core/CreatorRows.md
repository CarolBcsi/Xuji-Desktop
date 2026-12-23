# src/Xuji.Core/CreatorRows.cs

- CreatorRows · class · L7-L105 — public static class CreatorRows
- Rows · method · L11-L30 — static IEnumerable<string[]> Rows(string text,string header,int width,int limit)
- Identity · method · L32-L36 — static void Identity(string uid,DateTimeOffset captured)
- Aid · method · L38-L39 — static long Aid(string value)=>ArchiveCapture.Id(value)?long.Parse(value,CultureInfo.InvariantCulture):
- Number · method · L41-L45 — static int Number(string value,int max)
- Page · method · L47-L85 — public static CapturePage Page(string uid,DateTimeOffset captured,int page,int pages,int total,string text)
- Members · method · L87-L104 — public static CaptureCollection Members(string uid,DateTimeOffset captured,string collection,string site,
