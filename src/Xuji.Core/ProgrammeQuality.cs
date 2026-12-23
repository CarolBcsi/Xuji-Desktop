namespace Xuji.Core;

internal static class ProgrammeQuality {
    internal const int MinimumWidth=1920,MinimumHeight=1080;
    internal static bool MeetsMinimum(int width,int height)=>width>=MinimumWidth&&height>=MinimumHeight;
    internal static void Require(int width,int height){
        if(!MeetsMinimum(width,height))
            throw new InvalidDataException($"正片为 {width}×{height}，低于最低 1080p（1920×1080），不放大、不出片、不投稿。");
    }
    internal static async Task RequireFileAsync(string file,string encoder,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        var media=await new MediaEngine(encoder,probe).Probe(file,ct).ConfigureAwait(false);
        Require(media.Width,media.Height);
    }
}
