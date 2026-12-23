# src/Xuji.Core/NativeAlias.cs

- NativeAlias · class · L8-L100 — public static class NativeAlias
- Parse · method · L13-L19 — static SourceMatching.Parts Parse(string text)
- Valid · method · L20-L20 — static bool Valid(SourceMatching.Parts value)=>!value.Invalid&&!string.IsNullOrEmpty(value.Key);
- SameSeason · method · L21-L21 — static bool SameSeason(SourceMatching.Parts a,SourceMatching.Parts b)=>a.Season==b.Season&&a.Year==b.Year;
- For · method · L22-L22 — public static string[] For(Store db,string collection)=>Index(db).GetValueOrDefault(collection)??[];
- Index · method · L23-L51 — public static Dictionary<string,string[]> Index(Store db)
- Names · class · L53-L75 — internal sealed class Names
- Usable · variable · L56-L56 — public bool Usable{get;}
- Names · method · L57-L67 — public Names(string show,string[]? aliases)
- Exact · method · L68-L68 — public bool Exact(string value)=>keys.Contains(Parse(value));
- Hint · method · L69-L74 — public double Hint(string value)
- Score · method · L78-L99 — static double Score(string query,string name)
