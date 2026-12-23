# src/Xuji.Desktop/WebViewPlayResolver.cs

- WebViewPlayResolver · class · L12-L318 — public sealed class WebViewPlayResolver
- ReadPlayerTiming · method · L16-L33 — internal static async Task<PlayMedia> ReadPlayerTiming(PlayMedia media,
- Profile · variable · L34-L34 — public static string Profile=>Path.Combine(MediaLibraryPaths.WorkRoot,"webview");
- PreventBlockedNavigation · method · L35-L41 — static void PreventBlockedNavigation(CoreWebView2 core,Uri? expected=null)
- ResolveAsync · method · L43-L51 — public static async Task<PlayMedia> ResolveAsync(PlayPageRequest request,int seconds,CancellationToken token)
- ReadPageAsync · method · L54-L60 — public static async Task<string> ReadPageAsync(Uri url,int seconds,CancellationToken token)
- ExportCookiesAsync · method · L62-L71 — internal static async Task ExportCookiesAsync(CoreWebView2 core,params Uri[] urls)
- ReadCoreAsync · method · L73-L109 — static async Task<string> ReadCoreAsync(Uri url,int seconds,CancellationToken token)
- RunAsync · method · L111-L317 — static async Task<PlayMedia> RunAsync(PlayPageRequest request,int seconds,CancellationToken token)
