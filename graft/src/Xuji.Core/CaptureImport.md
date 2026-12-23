# src/Xuji.Core/CaptureImport.cs

- CaptureImport · class · L7-L140 — public static class CaptureImport
- Split · method · L13-L28 — static string[] Split(string line,char separator,int width,int number)
- Read · method · L30-L66 — static T Read<T>(string path,string header,Func<IEnumerable<string[]>,T> parse)
- Number · method · L68-L73 — static int Number(string value,int max,bool zero=false)
- Id · method · L74-L74 — static string Id(string value)=>ArchiveCapture.Id(value)?value:throw new InvalidDataException("账号、AID 或合集 ID 非有效正整数。");
- Site · method · L75-L75 — static string Site(string value)=>ArchiveCapture.Site(value)?value:throw new InvalidDataException("站点 ID 格式异常。");
- Captured · method · L76-L82 — static DateTimeOffset Captured(string value)
- ReadPage · method · L84-L114 — public static CapturePage ReadPage(string path)=>Read(path,PageHeader,rows=>
- ReadCollection · method · L116-L139 — public static CaptureCollection ReadCollection(string path)=>Read(path,CollectionHeader,rows=>
