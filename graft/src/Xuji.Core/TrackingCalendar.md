# src/Xuji.Core/TrackingCalendar.cs

- CalendarEpisode · class · L8-L8 — public sealed record CalendarEpisode(int Sort,int Episode,string Airdate);
- TrackingCalendar · class · L10-L138 — public static partial class TrackingCalendar
- FetchAsync · method · L20-L21 — public static Task<CalendarEpisode[]> FetchAsync(int subject,CancellationToken token=default)
- ReadSchedule · method · L25-L46 — internal static async Task<CalendarEpisode[]> ReadSchedule(HttpClient client,int subject,CancellationToken token)
- Read · method · L48-L101 — internal static async Task<CalendarEpisode[]> Read(HttpClient client,int subject,CancellationToken token,Action<int,JsonElement>? observe=null)
- Number · method · L103-L107 — static int Number(JsonElement n)
- ReadPage · method · L109-L137 — static async Task<JsonDocument> ReadPage(HttpClient client,HttpRequestMessage request,CancellationToken token)
