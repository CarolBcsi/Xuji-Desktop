# src/Xuji.Desktop/MediaCutInfo.cs

- MediaCutInfo · class · L9-L85 — internal sealed record MediaCutInfo(string FileName,long Bytes,long Written,string Tool,MediaInfo Media)
- PathFor · method · L10-L14 — internal static string PathFor(string file)
- Pin · method · L15-L23 — internal FileStream Pin()
- ReadAsync · method · L24-L45 — internal static async Task<MediaCutInfo> ReadAsync(string file,string tool,MediaCutInfo? previous,CancellationToken ct)
- Description · method · L46-L56 — internal string Description()
- Time · method · L57-L61 — internal static string Time(double seconds)
- ReadTime · method · L62-L75 — internal static double ReadTime(string text)
- Range · method · L76-L84 — internal (double Start,double End) Range(string from,string to,bool trim)
