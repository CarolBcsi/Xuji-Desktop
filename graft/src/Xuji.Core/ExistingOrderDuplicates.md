# src/Xuji.Core/ExistingOrderDuplicates.cs

- ExistingDuplicate · class · L3-L6 — public sealed record ExistingDuplicate(long Collection,string Season,int Episode,int Position,long Aid,string Bvid,
- Label · variable · L5-L5 — public string Label=>$"位置 {Position}  {Bvid}  av{Aid}  {Status}  {Title}";
- ExistingChoice · class · L8-L13 — public sealed record ExistingChoice(ExistingDuplicate Keep,ExistingDuplicate[] Remove)
- Preview · variable · L9-L11 — public string Preview=>$"合集 {Keep.Collection}  {Keep.Season}  ·  第 {Keep.Episode} 集\n{Keep.Notice}\n"+
- Same · method · L12-L12 — public bool Same(ExistingChoice other)=>Keep==other.Keep&&Remove.SequenceEqual(other.Remove);
- ExistingDuplicates · class · L15-L41 — public static class ExistingDuplicates
- List · method · L16-L33 — public static ExistingDuplicate[] List(CreatorDirectory snapshot)
- Choose · method · L34-L40 — public static ExistingChoice Choose(CreatorDirectory snapshot,ExistingDuplicate keep)
