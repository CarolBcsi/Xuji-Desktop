# src/Xuji.Core/LocalProgrammeQuality.cs

- LocalProgrammeException · class · L8-L8 — internal sealed class LocalProgrammeException(string message,Exception? cause=null):IOException(message,cause);
- LocalProgrammeQuality · class · L10-L100 — internal static class LocalProgrammeQuality
- Seen · class · L13-L19 — sealed class Seen(long bytes,DateTime written,int width,int height,MediaInfo? media,string? error)
- Lookup · method · L21-L35 — static Seen? Lookup(string path)
- TryGet · method · L36-L40 — internal static bool TryGet(string file,out int width,out int height)
- KnownLow · method · L41-L41 — internal static bool KnownLow(string file)=>TryGet(file,out var w,out var h)&&!ProgrammeQuality.MeetsMinimum(w,h);
- Issue · method · L42-L42 — internal static string? Issue(string file)=>Lookup(Path.GetFullPath(file))?.Error;
- Issue · method · L43-L44 — internal static string? Issue(LocalEpisodeFile file)=>
- Resolution · method · L45-L46 — internal static string? Resolution(int width,int height)=>ProgrammeQuality.MeetsMinimum(width,height)?null:
- Remember · method · L49-L53 — internal static void Remember(string file,int width,int height)
- ProbeAsync · method · L55-L92 — internal static async Task<MediaInfo> ProbeAsync(string file,string encoder,CancellationToken ct,bool refresh=false)
- RequireAsync · method · L94-L99 — internal static async Task<MediaInfo> RequireAsync(string file,string encoder,CancellationToken ct,bool refresh=false)
