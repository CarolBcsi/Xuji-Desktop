# src/Xuji.Core/PlotGlossary.cs

- PlotTerm · class · L6-L6 — internal sealed record PlotTerm(string Original,string Machine,string Preferred);
- PlotGlossary · class · L10-L80 — internal static class PlotGlossary
- Default · method · L11-L18 — internal static PlotTerm[] Default(int subject)=>subject switch
- Location · method · L19-L22 — static string Location(int subject)
- Verify · method · L23-L39 — static PlotTerm[] Verify(IEnumerable<PlotTerm> terms)
- Read · method · L40-L50 — internal static PlotTerm[] Read(int subject)
- Save · method · L51-L66 — internal static void Save(int subject,IEnumerable<PlotTerm> terms)
- Apply · method · L67-L79 — internal static string Apply(int subject,string original,string translated)
