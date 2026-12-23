# src/Xuji.Core/NvencPipeline.cs

- GpuRenderException · class · L5-L5 — public sealed class GpuRenderException(string message,Exception inner) : IOException(message,inner);
- NvencPipeline · class · L10-L83 — internal static class NvencPipeline
- Device · variable · L14-L15 — internal static string[] Device=>["-init_hw_device","cuda=gpu:0","-filter_hw_device","gpu",
- CanStayOnGpu · method · L18-L19 — internal static bool CanStayOnGpu(MediaInfo input,int width,int height)=>
- Decode · method · L20-L22 — internal static string[] Decode(MediaInfo input,bool resident=false)=>["-threads:v","1","-hwaccel","cuda","-hwaccel_device","gpu",
- Encode · method · L23-L34 — internal static string[] Encode(int cq,RenderSpeed speed=RenderSpeed.Balanced)
- Fit · method · L35-L48 — internal static string Fit(MediaInfo input,int width,int height,bool resident=false)
- RetryTransfer · method · L49-L54 — internal static bool RetryTransfer(IOException ex)
- RenderAsync · method · L55-L66 — internal static async Task RenderAsync(string ffmpeg,string path,Func<bool,string[]> args,bool resident,
- Run · method · L67-L82 — internal static async Task Run(string ffmpeg,string[] args,CancellationToken ct,EncodeProgress? progress=null)
