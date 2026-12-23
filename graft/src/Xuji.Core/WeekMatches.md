# src/Xuji.Core/WeekMatches.cs

- WeekMatch · class · L3-L3 — public sealed record WeekMatch(string Show,int Subject,string Reason,bool Unique);
- WeekMatches · class · L7-L88 — public static class WeekMatches
- Title · class · L8-L8 — sealed record Title(string Text,string Kind,SourceMatching.Parts Parts);
- Subject · class · L9-L9 — sealed record Subject(int Id,int Year,Title[] Titles);
- Titles · method · L11-L14 — static Title[] Titles(IEnumerable<(string Text,string Kind)> names)=>
- Consistent · method · L18-L27 — static bool Consistent(Title[] titles,int season,ref int year)
- Find · method · L29-L87 — public static WeekMatch[] Find(ShowRow[] library,BangumiEntry[] entries,int season,CancellationToken token=default)
