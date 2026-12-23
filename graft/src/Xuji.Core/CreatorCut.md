# src/Xuji.Core/CreatorCut.cs

- CutRequest · class · L6-L13 — public sealed record CutRequest(string Source,string Tail,string Output,double Start,double? End,int Crf)
- Route · variable · L7-L7 — public RenderRoute Route {get;init;}=RenderRoute.Nvenc;
- Speed · variable · L8-L8 — public RenderSpeed Speed {get;init;}=RenderSpeed.Balanced;
- AutoQuality · variable · L9-L9 — public bool AutoQuality {get;init;}
- Revision · variable · L10-L10 — internal NativeReview? Revision {get;init;}
- TailDigest · variable · L11-L11 — internal string? TailDigest {get;init;}
- BeforeRevisionSave · variable · L12-L12 — internal Action? BeforeRevisionSave {get;init;}
- CutResult · class · L14-L18 — public sealed record CutResult(string Output,string Sha256,MediaInfo Media)
- Source · variable · L15-L15 — internal string? Source {get;init;}
- SourceWidth · variable · L16-L16 — internal int SourceWidth {get;init;}
- SourceHeight · variable · L17-L17 — internal int SourceHeight {get;init;}
- CreatorCut · class · L21-L141 — public static class CreatorCut
- Local · method · L22-L25 — static string Local(string file)
- Seconds · method · L26-L26 — static string Seconds(double seconds)=>seconds.ToString("0.######",CultureInfo.InvariantCulture);
- Render · method · L28-L140 — public static async Task<CutResult> Render(CutRequest request,string ffmpeg,
