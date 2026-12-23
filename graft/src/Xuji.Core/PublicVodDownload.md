# src/Xuji.Core/PublicVodDownload.cs

- PublicVodDownload · class · L7-L134 — public static class PublicVodDownload
- Read · method · L10-L17 — static async Task<byte[]> Read(Uri url,CancellationToken token)
- Valid · method · L18-L22 — static bool Valid(byte[] b)
- Hash · method · L23-L23 — static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
- Publish · method · L24-L24 — static Task Publish(string path,byte[] data,CancellationToken token)=>SegmentTransfer.Publish(path,data,token);
- DownloadAsync · method · L25-L27 — internal static Task<string> DownloadAsync(PublicVodTarget target,string root,string encoder,
- DownloadCore · method · L28-L133 — internal static async Task<string> DownloadCore(PublicVodTarget target,string root,string encoder,
