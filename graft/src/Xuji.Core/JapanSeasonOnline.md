# src/Xuji.Core/JapanSeasonOnline.cs

- TrackingCalendar · class · L7-L11 — public static partial class TrackingCalendar
- ReadSeasonPage · method · L9-L10 — internal static Task<JsonDocument> ReadSeasonPage(HttpClient? client,HttpRequestMessage request,CancellationToken ct)=>
- JapanSeason · class · L13-L83 — public static partial class JapanSeason
- VerifyAsync · method · L14-L15 — public static Task<JapanSeasonCandidate> VerifyAsync(int subject,CancellationToken ct=default)=>
- DiscoverAsync · method · L17-L18 — public static Task<JapanSeasonCandidate[]> DiscoverAsync(int year,int quarter,IProgress<string>? progress=null,
- Request · method · L20-L25 — static HttpRequestMessage Request(HttpMethod method,string path)
- Verify · method · L26-L37 — internal static async Task<JapanSeasonCandidate> Verify(HttpClient? client,int subject,CancellationToken ct)
- Discover · method · L39-L82 — internal static async Task<JapanSeasonCandidate[]> Discover(HttpClient? client,int year,int quarter,
