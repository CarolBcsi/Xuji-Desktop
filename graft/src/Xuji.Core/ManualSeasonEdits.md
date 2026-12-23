# src/Xuji.Core/ManualSeasonEdits.cs

- ManualSeasonAction · enum · L3-L3 — internal enum ManualSeasonAction { Add, Dissolve, Release }
- ManualSeasonEdit · class · L4-L7 — internal sealed record ManualSeasonEdit(long Uid,long Collection,string Title,long Aid,string Bvid,long Section,bool Verified,string Stamp)
- Label · variable · L5-L6 — public string Label=>Aid!=0?$"加入待核 · {Title} · {Collection} · 小节 {Section} · {Bvid}":
- ManualSection · class · L8-L10 — internal sealed record ManualSection(long Id,string Title,int Count)
- Label · variable · L9-L9 — public string Label=>$"{Title} · 小节 {Id} · 共 {Count} 条";
- ManualSeasonPrompt · class · L11-L11 — internal sealed record ManualSeasonPrompt(ManualSeasonAction Action,string Text,ManualSection[] Sections);
- Store · class · L13-L56 — public sealed partial class Store
- ManualSeasonEdits · method · L14-L22 — internal ManualSeasonEdit[] ManualSeasonEdits(long uid)
- ReserveManualEdit · method · L25-L36 — internal void ReserveManualEdit(ManualSeasonEdit edit)=>Atomic(()=>
- CompleteManualEdit · method · L38-L55 — internal void CompleteManualEdit(ManualSeasonEdit edit,bool release,bool added=false)=>Atomic(()=>
