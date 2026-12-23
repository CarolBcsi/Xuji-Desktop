# src/Xuji.Core/SegmentTransfer.cs

- SegmentTransfer · class · L2-L72 — internal static class SegmentTransfer
- Reception · class · L4-L21 — internal sealed class Reception(int parts,long limit,IProgress<string>? progress)
- Received · method · L9-L9 — internal void Received(int size)=>Received(size,Environment.TickCount64);
- Received · method · L10-L20 — internal void Received(int size,long now)
- ReleaseParts · method · L25-L38 — internal static void ReleaseParts(Func<string,string> at,string[] checks,bool hls)
- Publish · method · L40-L53 — internal static async Task Publish(string path,byte[] data,CancellationToken token)
- ResetDuringHandshake · method · L55-L61 — internal static bool ResetDuringHandshake(HttpRequestException error)
- Read · method · L62-L71 — internal static async Task<byte[]> Read(Func<Task<byte[]>> attempt,CancellationToken token)
