# src/Xuji.Core/LocalEpisodeRender.cs

- LocalEpisodeRender · class · L7-L232 — internal static class LocalEpisodeRender
- Stamp · class · L10-L10 — sealed record Stamp(string Path,long Bytes,long Written);
- Receipt · class · L11-L11 — sealed record Receipt(string Version,Stamp Source,Stamp Output,RenderEvidence Evidence);
- AutomaticPreferences · method · L15-L19 — internal static RenderPreferences AutomaticPreferences()
- ForAutomatic · method · L20-L21 — internal static RenderPreferences ForAutomatic(RenderPreferences saved)=>saved.Route==RenderRoute.Nvenc?saved:
- Snapshot · method · L23-L31 — static Stamp Snapshot(string path)
- Episode · method · L33-L43 — static int Episode(string root,string file,bool original,out string title)
- Locate · method · L45-L52 — static (string Receipt,int Episode,string Title) Locate(MediaFolders folders,string source,string output)
- Occupied · method · L55-L56 — internal static bool Occupied(string source,string output)=>
- Occupied · method · L57-L62 — static bool Occupied(string output,(string Receipt,int Episode,string Title) slot)
- Claim · method · L64-L67 — static FileStream Claim(string path)
- Read · method · L70-L70 — internal static RenderEvidence? Read(string source,string output)=>Read(source,output,out _);
- Read · method · L71-L71 — internal static RenderEvidence? Read(string source,string output,out string? issue)=>Read(source,output,out issue,false);
- BeforeSourceChange · method · L74-L74 — internal static RenderEvidence? BeforeSourceChange(string source,string output)=>Read(source,output,out _,true);
- Read · method · L75-L100 — static RenderEvidence? Read(string source,string output,out string? issue,bool historical)
- PrepareAsync · method · L102-L231 — internal static async Task<RenderEvidence> PrepareAsync(string source,string output,string encoder,string configuredTail,
