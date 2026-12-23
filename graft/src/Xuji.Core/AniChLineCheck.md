# src/Xuji.Core/AniChLineCheck.cs

- Store · class · L7-L15 — public sealed partial class Store
- AniChTransport · method · L8-L14 — internal static SocketsHttpHandler AniChTransport()
- AniChLineCheck · class · L17-L108 — public static partial class AniChLineCheck
- CheckAsync · method · L21-L22 — public static async Task<string> CheckAsync(AniChLine line,CancellationToken token)=>
- CheckCoreAsync · method · L24-L80 — internal static async Task<string> CheckCoreAsync(AniChLine line,HttpMessageHandler transport,CancellationToken token)
- IsMp4Header · method · L82-L82 — static bool IsMp4Header(byte[] data)=>data.Length>=16&&data.AsSpan(4,4).SequenceEqual("ftyp"u8);
- ProbeRead · method · L84-L107 — static async Task<byte[]> ProbeRead(HttpClient client,Uri uri,bool maybePlaylist,CancellationToken ct)
