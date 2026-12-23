# src/Xuji.Core/EpisodeMatrix.cs

- EpisodeCell · class · L3-L13 — public sealed record EpisodeCell(int Episode,bool Source,bool Local,bool Rendered,string State,
- Aid · variable · L5-L5 — public long? Aid {get;init;}
- Bvid · variable · L6-L6 — public string Bvid {get;init;}="";
- Collection · variable · L7-L7 — public string Collection {get;init;}="";
- Current · variable · L8-L8 — public int? Current {get;init;}
- Proposed · variable · L9-L9 — public int? Proposed {get;init;}
- SourceText · variable · L10-L10 — public string SourceText=>Source?"有":"无";
- LocalText · variable · L11-L11 — public string LocalText=>Local?"有":"无";
- RenderedText · variable · L12-L12 — public string RenderedText=>Rendered?"有":"无";
- EpisodeSheet · class · L14-L14 — public sealed record EpisodeSheet(EpisodeCell[] Rows,string Summary);
- EpisodeMatrix · class · L18-L115 — public static class EpisodeMatrix
- StateOf · method · L19-L28 — static string StateOf(string value)=>value switch
- Repeated · method · L29-L29 — static HashSet<T> Repeated<T>(IEnumerable<T> values)=>values.GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
- Count · method · L30-L33 — static string Count(string name,IEnumerable<int> values)
- Build · method · L34-L114 — public static EpisodeSheet Build(SiteDetail detail,CapturePosition[]? archive)
