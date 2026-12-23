# src/Xuji.Core/WebPlotTranslation.cs

- WebPlotTranslation · class · L9-L102 — internal static class WebPlotTranslation
- RequestAsync · method · L13-L13 — internal static Task<string> RequestAsync(string source,CancellationToken ct)=>Online.Value.TranslateAsync(source,ct);
- Endpoint · class · L15-L101 — internal sealed class Endpoint(HttpClient http)
- TranslateAsync · method · L22-L56 — internal async Task<string> TranslateAsync(string source,CancellationToken ct)
- Valid · method · L58-L60 — static bool Valid(string value,string source)=>value.Length is >0 and <=4000&&
- Pause · method · L61-L61 — void Pause(int provider,long delay)=>resume[provider]=Math.Max(resume[provider],Environment.TickCount64+delay);
- Request · method · L63-L100 — async Task<string> Request(string source,int provider,CancellationToken ct)
