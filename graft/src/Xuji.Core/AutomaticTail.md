# src/Xuji.Core/AutomaticTail.cs

- AutomaticTail · class · L7-L119 — public static class AutomaticTail
- Original · method · L13-L23 — static string Original()
- Folder · variable · L24-L24 — static string Folder=>Path.Combine(MediaLibraryPaths.WorkRoot,"automatic-tail");
- Existing · method · L25-L31 — static string? Existing()
- Available · method · L34-L37 — public static bool Available()
- DefaultAvailable · method · L38-L41 — internal static bool DefaultAvailable()
- Verify · method · L43-L46 — static async Task Verify(FileStream input,CancellationToken token)
- CheckCopy · method · L48-L56 — static async Task CheckCopy(string path,string encoder,CancellationToken token)
- SelectAsync · method · L58-L118 — internal static async Task<(string Path,string? Digest)> SelectAsync(
