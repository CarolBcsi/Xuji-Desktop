# src/Xuji.Core/RunTailBuffer.cs

- RunTailBuffer · class · L5-L86 — internal sealed class RunTailBuffer : IDisposable
- Key · class · L6-L7 — internal sealed record Key(string Digest,string Encoder,long EncoderBytes,long Written,int Width,int Height,
- Identify · method · L14-L20 — internal static Key? Identify(string digest,string encoder,MediaInfo left,RenderSpeed speed,int cq)
- Evict · method · L21-L25 — void Evict()
- Dispose · method · L26-L31 — public void Dispose()
- TryReadAsync · method · L32-L59 — internal async Task<bool> TryReadAsync(Key? match,string path,CancellationToken ct)
- Remember · method · L62-L85 — internal void Remember(Key? value,string verifiedPart,string root)
