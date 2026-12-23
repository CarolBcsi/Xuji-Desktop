# src/Xuji.Core/RenderRoute.cs

- RenderRoute · enum · L4-L4 — public enum RenderRoute { Standard=0, Vulkan=1, Resolve=2, Nvenc=3 }
- RenderRoutes · class · L5-L55 — public static class RenderRoutes
- Label · method · L6-L8 — public static string Label(this RenderSpeed speed)=>speed switch
- Label · method · L9-L15 — public static string Label(this RenderRoute route)=>route switch
- NvencCq · method · L18-L18 — public static int NvencCq(int factor)=>(int)Math.Clamp((long)factor-5,1,51);
- NvencLabel · method · L19-L20 — public static string NvencLabel(int factor)=>factor==RenderPreferences.Default.Factor
- SelectCq · method · L21-L24 — internal static int SelectCq(int factor,MediaInfo source,MediaInfo? tail=null)
- AutomaticCq · method · L25-L45 — internal static int AutomaticCq(MediaInfo source,MediaInfo? tail=null)
- Description · method · L46-L50 — public static string Description(this RenderPreferences prefs)
- StandardHeight · method · L53-L54 — internal static bool StandardHeight(int height)=>height is
- ResolveRenderRequest · class · L56-L57 — internal sealed record ResolveRenderRequest(string Source,string Tail,string Destination,
- IResolveRenderAdapter · interface · L58-L60 — internal interface IResolveRenderAdapter
- RenderAsync · method · L59-L59 — Task RenderAsync(ResolveRenderRequest request,CancellationToken cancellation);
