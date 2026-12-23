namespace Xuji.Core;

// Route selection alone never authorizes an external render. The queue must consume a per-job permit.
public enum RenderRoute { Standard=0, Vulkan=1, Resolve=2, Nvenc=3 }
public static class RenderRoutes {
    public static string Label(this RenderSpeed speed)=>speed switch{
        RenderSpeed.Balanced=>"均衡 P4",RenderSpeed.Fast=>"快速 P3",RenderSpeed.Quality=>"精细 P5",_=>"未知速度"
    };
    public static string Label(this RenderRoute route)=>route switch{
        RenderRoute.Standard=>"FFmpeg 标准（CPU）",
        RenderRoute.Nvenc=>"NVIDIA NVENC 显卡编码",
        RenderRoute.Vulkan=>"Vulkan 优先解码",
        RenderRoute.Resolve=>"Resolve 按需（逐条授权）",
        _=>"未知处理方式"
    };
    // The stored default (26) is shared with x264 and old queue snapshots.
    // Only the default NVENC setting adapts. Explicit settings retain their mapping.
    public static int NvencCq(int factor)=>(int)Math.Clamp((long)factor-5,1,51);
    public static string NvencLabel(int factor)=>factor==RenderPreferences.Default.Factor
        ?"自动 CQ 24–26":$"CQ {NvencCq(factor)}";
    internal static int SelectCq(int factor,MediaInfo source,MediaInfo? tail=null){
        if(factor!=RenderPreferences.Default.Factor)return NvencCq(factor);
        return AutomaticCq(source,tail);
    }
    internal static int AutomaticCq(MediaInfo source,MediaInfo? tail=null){
        // Average encoded bits per pixel and frame, normalized to AVC. A
        // lightly compressed source gets more headroom. Missing data uses 25.
        static double Fps(string value){
            if(value.Split('/') is [var a,var b]&&long.TryParse(a,out var n)&&long.TryParse(b,out var d)&&d>0
                &&n/(double)d is >=10 and <=120)return n/(double)d;
            return 0;
        }
        static int Grade(MediaInfo media){
            if(media.VideoBitRate<=0||media.Width<=0||media.Height<=0)return 25;
            double rate=Fps(media.FrameRate);
            if(rate==0)rate=Fps(media.NominalFrameRate);
            if(rate==0)return 25;
            double density=media.VideoBitRate/((double)media.Width*media.Height*rate);
            if(media.VideoCodec is "hevc" or "av1" or "vp9")density*=1.5;
            return density switch {<0.05=>26,<0.10=>25,_=>24};
        }
        // Keep detail in the main programme even when the tail is very long.
        var primary=Grade(source);
        return tail==null?primary:Math.Min(primary,Grade(tail));
    }
    public static string Description(this RenderPreferences prefs){
        var copy=prefs.PreferCopy&&prefs.Route is RenderRoute.Nvenc or RenderRoute.Standard?"优先流拷贝 · ":"";
        var quality=prefs.Route==RenderRoute.Nvenc?$"{NvencLabel(prefs.Factor)} · {prefs.Speed.Label()}":$"CRF {prefs.Factor}";
        return copy+prefs.Route.Label()+" · "+quality;
    }
    // Only ordinary video heights enter the optional acceleration/copy paths.
    // Other sources keep their own dimensions, rounded down to complete 4:2:0 pixels.
    internal static bool StandardHeight(int height)=>height is
        144 or 180 or 240 or 270 or 360 or 480 or 540 or 576 or 720 or 1080 or 1440 or 2160 or 4320;
}
internal sealed record ResolveRenderRequest(string Source,string Tail,string Destination,
    string SourceHash,string TailHash,MediaInfo Main,MediaInfo Ending,RenderPreferences Settings);
internal interface IResolveRenderAdapter {
    Task RenderAsync(ResolveRenderRequest request,CancellationToken cancellation);
}
