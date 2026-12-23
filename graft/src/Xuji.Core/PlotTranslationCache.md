# src/Xuji.Core/PlotTranslationCache.cs

- PlotTranslationCache · class · L7-L123 — internal static class PlotTranslationCache
- Entry · class · L10-L10 — sealed record Entry(string Source,string Chinese,DateTimeOffset At);
- Episode · class · L11-L11 — sealed record Episode(int Subject,int Ep,int Id,int? Type,int Sort,string Source,DateTimeOffset At);
- FilePath · variable · L12-L12 — static string FilePath=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"简介译文","machine-v1.json");
- EpisodePath · variable · L13-L13 — static string EpisodePath=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"简介译文","episodes-v1.json");
- Valid · method · L14-L18 — static bool Valid(string? source,string? result)=>
- Optional · method · L19-L20 — static bool Optional(Exception e)=>e is IOException or InvalidDataException or JsonException or
- Load · method · L21-L32 — static T[] Load<T>(string path,Func<T,DateTimeOffset> date,int days) where T:class
- Load · method · L33-L33 — static Entry[] Load(string path)=>Load<Entry>(path,e=>e.At,30);
- Save · method · L34-L42 — static void Save<T>(string file,IEnumerable<T> items)
- Read · method · L43-L50 — internal static string Read(string source)
- Remember · method · L51-L59 — internal static void Remember(string source,string result)
- ReplaceEpisodes · method · L65-L80 — internal static void ReplaceEpisodes(int subject,int requested,
- VerifiedSource · method · L81-L92 — static string VerifiedSource(int subject,int ep)
- ReadEpisode · method · L93-L100 — internal static string ReadEpisode(int subject,int ep)
- ReadEpisodeAsync · method · L101-L111 — internal static async Task<string> ReadEpisodeAsync(int subject,int ep,
- TranslateAsync · method · L112-L122 — internal static async Task<string> TranslateAsync(string source,CancellationToken ct)
