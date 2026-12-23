# src/Xuji.Core/TrackedLocalFiles.cs

- TrackedLocalFiles · class · L8-L92 — public static class TrackedLocalFiles
- Plain · method · L16-L21 — static bool Plain(DirectoryInfo folder)
- Locate · method · L22-L42 — public static string? Locate()
- Key · method · L43-L43 — static string Key(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));
- Scan · method · L45-L91 — public static Dictionary<string,int[]> Scan(string folder,IEnumerable<ShowRow> owners,CancellationToken token=default)
