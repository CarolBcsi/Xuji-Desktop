# src/Xuji.Core/DirectMedia.cs

- DirectMedia · class · L9-L259 — public static class DirectMedia
- TransferTimeout · variable · L12-L12 — internal static TimeSpan TransferTimeout=>TimeSpan.FromSeconds(15);
- Open · method · L13-L22 — static async Task<HttpResponseMessage> Open(HttpClient client,HttpRequestMessage request,
- TooSlow · method · L23-L24 — internal static bool TooSlow(long elapsed,long bytes,long remaining)=>
- RestartDirect · class · L25-L25 — sealed class RestartDirect():IOException("视频传输不完整。");
- DownloadAsync · method · L26-L37 — public static Task<string> DownloadAsync(PlayMedia media,string root,string encoder,IProgress<string>? progress,
- DownloadAsync · method · L38-L40 — public static Task<string> DownloadAsync(Uri url,string root,string encoder,IProgress<string>? progress,
- DownloadFile · method · L41-L52 — static async Task<string> DownloadFile(Uri url,string root,string encoder,IProgress<string>? progress,
- CheckResponse · method · L53-L63 — static void CheckResponse(HttpResponseMessage response)
- Size · method · L64-L76 — static long Size(HttpResponseMessage response)
- Interrupted · method · L77-L78 — static bool Interrupted(IOException ex)=>ex is HttpIOException{HttpRequestError:HttpRequestError.ResponseEnded or HttpRequestError.ConnectionError}||
- Receive · method · L80-L182 — static async Task Receive(HttpResponseMessage initial,Uri origin,Uri? referer,string temp,Action? guard,
- Once · method · L183-L258 — static async Task<string> Once(Uri url,string root,string encoder,IProgress<string>? progress,
