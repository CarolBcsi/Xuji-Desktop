# src/Xuji.Core/EditionPolicy.cs

- EditionReview · class · L3-L4 — public sealed record EditionReview(string Show,int Season,string Title,string Intent,long Generation,
- EditionRow · class · L5-L6 — public sealed record EditionRow(int Episode,string Source,string Provider,string Line,string Language,
- EditionRule · class · L8-L15 — public sealed record EditionRule(string Mode,bool Exclude,long Revision)
- Valid · variable · L9-L9 — internal bool Valid=>Mode is "不限" or "简中优先" or "仅简中";
- Active · variable · L10-L10 — internal bool Active=>Mode!="不限"||Exclude;
- Accepts · method · L11-L12 — internal bool Accepts(EditionMark mark)=>Valid&&(!Exclude||!mark.Extra)&&
- HasHans · method · L13-L13 — internal static bool HasHans(EditionMark mark)=>mark.Language is "简中" or "简繁";
- Priority · method · L14-L14 — internal int Priority(EditionMark mark)=>Mode=="简中优先"&&HasHans(mark)?0:1;
- Store · class · L17-L127 — public sealed partial class Store
- CurrentEdition · method · L19-L32 — EditionRule CurrentEdition(string show,int season)
- Mark · method · L33-L49 — EditionMark Mark(SourceRoute route)
- ApplyEdition · method · L50-L61 — SourceRoute[] ApplyEdition(SourceRoute[] raw,EditionRule rule)
- DescribeEdition · method · L62-L95 — EditionReview DescribeEdition(string show,int season,EditionRule? requested,CancellationToken token)
- ReadEdition · method · L96-L97 — public EditionReview ReadEdition(string show,int season,CancellationToken token=default)=>
- PreviewEdition · method · L98-L109 — public EditionReview PreviewEdition(EditionReview previous,string mode,bool excludeExtras,CancellationToken token=default)
- SaveEdition · method · L110-L126 — public void SaveEdition(EditionReview preview,CancellationToken token=default)=>Atomic(()=>
