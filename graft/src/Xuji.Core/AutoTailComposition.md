# src/Xuji.Core/AutoTailComposition.cs

- AutoTailSettings · class · L8-L221 — public static partial class AutoTailSettings
- Proof · class · L10-L10 — sealed record Proof(string Recipe,long Size,string Hash);
- EncodingProfile · class · L11-L11 — readonly record struct EncodingProfile(RenderSpeed Speed,int? Cq);
- Seconds · method · L12-L12 — static string Seconds(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
- IsComposed · method · L16-L20 — internal static bool IsComposed(string file)
- AllowedSize · method · L21-L22 — internal static bool AllowedSize(FileStream file)=>file.Length is >0 and <=1073741824||
- ResolveRevisionAsync · method · L23-L31 — internal static async Task<CutRequest> ResolveRevisionAsync(CutRequest request,string encoder,
- Capture · method · L33-L41 — internal static Frozen Capture(AutoTailKind kind,string? encoder,CancellationToken ct,IProgress<string>? progress=null,
- ComposeAsync · method · L42-L43 — internal static Task<(string Path,string Digest)?> ComposeAsync(AutoTailKind kind,string? encoder,
- ComposeAsync · method · L44-L155 — static async Task<(string Path,string Digest)?> ComposeAsync(AutoTailKind kind,string? encoder,
- Claim · method · L156-L163 — static async Task<FileStream> Claim(string gate,CancellationToken ct)
- Join · method · L164-L220 — static async Task Join(string encoder,MediaEngine engine,Part[] parts,Dictionary<string,MediaInfo> media,
