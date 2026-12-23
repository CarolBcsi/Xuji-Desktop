# src/Xuji.Core/SourceMatching.cs

- SourceMatching · class · L9-L173 — public static class SourceMatching
- Parts · class · L15-L15 — internal readonly record struct Parts(string Key, int Season, int Year, bool Invalid, int Part=0);
- LCMapStringEx · method · L17-L19 — [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
- Simplify · method · L21-L31 — internal static string Simplify(string text)
- Prepare · method · L33-L42 — private static string Prepare(string text)
- Compact · method · L45-L46 — private static string Compact(string text) =>
- Normalize · method · L48-L48 — public static string Normalize(string text) => Compact(Prepare(text));
- IsPart · method · L54-L55 — static bool IsPart(string raw,Match m)=>m.Success&&m.Index>0&&
- Cour · method · L56-L56 — internal static int Cour(string title)=>Parse(title).Part;
- PartSpelling · method · L57-L61 — internal static string PartSpelling(string title)
- SeasonNumber · method · L63-L75 — private static int SeasonNumber(string value)
- Parse · method · L77-L128 — internal static Parts Parse(string text)
- Classify · method · L130-L162 — public static string Classify(string title, string[] names, int season, int year)
- ClassifyAll · method · L165-L172 — public static string[] ClassifyAll(string[] titles, string[] names, int season, int year)
