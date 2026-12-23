# src/Xuji.Core/FlowDetails.cs

- FlowDetails · class · L11-L128 — public static class FlowDetails
- Snapshot · class · L13-L13 — sealed record Snapshot(string Work,string Title,int Season,JsonElement Payload);
- Parse · method · L23-L53 — public static EpisodePack Parse(SourceCandidate hit,string raw)
- Text · method · L55-L55 — static string Text(JsonElement value)=>value.GetString()??throw new InvalidDataException("分集详情缺少文本。");
- MatchIdentity · method · L56-L63 — static void MatchIdentity(JsonElement obj,SourceCandidate hit,string id,string title)
- Number · method · L65-L69 — internal static int Number(string label)
- Line · method · L70-L84 — internal static EpisodeLine Line(string name,IEnumerable<string> labels)
- Html · method · L86-L96 — static EpisodeLine[] Html(JsonElement payload,bool seven)
- Nested · method · L98-L105 — static EpisodeLine[] Nested(JsonElement payload,SourceCandidate hit)
- Delimited · method · L107-L114 — static EpisodeLine[] Delimited(JsonElement info,SourceCandidate hit)
- Labels · method · L116-L127 — static IEnumerable<string> Labels(string list)
