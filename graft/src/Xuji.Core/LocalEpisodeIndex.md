# src/Xuji.Core/LocalEpisodeIndex.cs

- LocalEpisodeFile · class · L7-L7 — internal sealed record LocalEpisodeFile(string Show,int Episode,string Path,long Bytes,DateTime LastWriteUtc);
- LocalEpisodeIndex · class · L9-L85 — internal static class LocalEpisodeIndex
- Key · method · L19-L19 — static string Key(string name)=>string.Concat(name.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));
- ExcludedLeaf · method · L20-L20 — static bool ExcludedLeaf(string name)=>name.Equals("Temp",StringComparison.OrdinalIgnoreCase)||Excluded.IsMatch(name);
- Episode · method · L23-L37 — internal static int Episode(string path,out string title)
- Read · method · L39-L84 — internal static LocalEpisodeFile[] Read(string root,IEnumerable<ShowRow> owners,CancellationToken ct=default)
