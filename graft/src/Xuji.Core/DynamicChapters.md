# src/Xuji.Core/DynamicChapters.cs

- Store · class · L9-L176 — public sealed partial class Store
- ChapterLayout · class · L10-L10 — sealed record ChapterLayout(string Host,string Names,string Lists,string Episodes);
- LoadChapters · method · L12-L24 — static Dictionary<string,ChapterLayout> LoadChapters()
- SupportsFlowPage · method · L25-L25 — public static bool SupportsFlowPage(string provider)=>Chapters.Value.ContainsKey(provider);
- FlowDetailUri · method · L26-L40 — static (Uri Url,string Work) FlowDetailUri(SourceCandidate hit)
- DirectLabel · method · L41-L41 — static string DirectLabel(XElement node)=>string.Concat(node.Nodes().OfType<XText>().Select(t=>t.Value)).Trim();
- CardEpisode · method · L46-L63 — static int CardEpisode(XElement a)
- CardPage · method · L64-L78 — static Uri CardPage(SourceCandidate hit,Uri detail,string? href)
- FlowChapters · method · L79-L143 — internal static EpisodeLine[] FlowChapters(SourceCandidate hit,string body,Dictionary<(string,int),string>? links=null)
- ResolveFlowPage · method · L144-L175 — internal static Uri ResolveFlowPage(SourceCandidate hit,string html,SourceRoute route)
