# src/Xuji.Core/PlayerPageLink.cs

- PlayerPageLink · class · L9-L96 — public static class PlayerPageLink
- WithTiming · method · L12-L32 — internal static PlayMedia WithTiming(PlayMedia media,IEnumerable<string> observations)
- Mp4Size · method · L34-L40 — internal static long? Mp4Size(int status,string mime,string? contentRange)
- EndUnsupported · method · L43-L45 — internal static bool EndUnsupported(PlayPageRequest request,long? firstUnsupported,long now,
- NoMedia · method · L48-L48 — internal static TimeoutException NoMedia(int seconds)=>new($"播放页在 {seconds} 秒内没有请求媒体地址，当前线路超时。");
- MediaProblem · method · L51-L60 — internal static string? MediaProblem(Uri address)
- Challenge · method · L61-L63 — internal static bool Challenge(string html)=>Regex.IsMatch(html,
- StopForHttp · method · L64-L68 — internal static Exception? StopForHttp(int status,int retrySeconds=0)=>status switch
- TryFallback · method · L70-L76 — internal static bool TryFallback(PlayPageRequest request,string html,PlayMedia? pending,out Uri target)
- TryRead · method · L77-L95 — public static bool TryRead(string html,Uri page,out Uri target)
