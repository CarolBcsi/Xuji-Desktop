# src/Xuji.Core/MediaIntegrity.cs

- MediaIntegrityException · class · L6-L7 — public sealed class MediaIntegrityException(string reason,Exception? inner=null)
- MediaEngine · class · L9-L97 — public sealed partial class MediaEngine
- Seconds · method · L13-L13 — static string Seconds(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
- Number · method · L14-L14 — static double Number(string? field)=>double.TryParse(field,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:double.NaN;
- Metric · method · L15-L21 — static double Metric(string data,string key)
- VerifyMedia · method · L22-L72 — async Task<MediaInfo> VerifyMedia(string path,string source,string? tail,MediaInfo left,MediaInfo? right,
- CompareFrame · method · L75-L83 — async Task CompareFrame(string input,string path,double start,double point,MediaInfo target,bool tail,CancellationToken token)
- AudioStats · method · L84-L90 — async Task<(double Level,double Crossings)> AudioStats(string input,double point,CancellationToken token)
- Inspect · method · L92-L96 — internal async Task Inspect(string source,string tail,string output,CancellationToken token=default,bool gpu=false)
- Store · class · L99-L118 — public sealed partial class Store
- InspectRender · method · L100-L117 — public async Task<string> InspectRender(RenderJob job,string encoder,CancellationToken token=default)
