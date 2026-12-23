# src/Xuji.Core/VideoCoverFrames.cs

- VideoCoverFrame · class · L5-L7 — public sealed record VideoCoverFrame(double Seconds,byte[] Jpeg)
- HardwareDecoded · variable · L6-L6 — public bool HardwareDecoded{get;init;}
- VideoCoverFrames · class · L9-L97 — public static class VideoCoverFrames
- Duration · method · L10-L11 — internal static double Duration(MediaInfo media)=>media.VideoLength>0&&double.IsFinite(media.VideoLength)?
- RenderRevisionAsync · method · L15-L31 — internal static async Task<CutResult> RenderRevisionAsync(CutRequest request,string ffmpeg,CancellationToken token=default,
- SampleAsync · method · L33-L34 — public static Task<VideoCoverFrame[]> SampleAsync(string ffmpeg,string file,CancellationToken ct=default,
- SampleCoreAsync · method · L36-L96 — internal static async Task<VideoCoverFrame[]> SampleCoreAsync(string ffmpeg,string file,CancellationToken ct,
- Store · class · L99-L142 — public sealed partial class Store
- RecordCoverBoundary · method · L100-L108 — internal void RecordCoverBoundary(CutResult result,double seconds)=>Atomic(()=>
- CoverProgrammeAsync · method · L110-L141 — internal async Task<double?> CoverProgrammeAsync(string ffmpeg,string file,string digest,CancellationToken ct,string? localSource=null)
