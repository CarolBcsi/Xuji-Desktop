# src/Xuji.Core/NativeCategories.cs

- NativeCategory · class · L5-L8 — public sealed record NativeCategory(int Tid,string Group,string Name,int? ModernId=null)
- Animation · variable · L6-L6 — public bool Animation=>Group is "动画" or "动漫" or "动画区"||Name is "动画" or "动漫" or "动画区" or "综合动画" or "动画综合";
- Label · variable · L7-L7 — public string Label=>string.IsNullOrWhiteSpace(Group)||Group==Name?Name:Group+" · "+Name;
- NativeCreator · class · L10-L82 — public sealed partial class NativeCreator
- Categories · variable · L11-L11 — public NativeCategory[] Categories {get;private set;}=[];
- CategoryStatus · variable · L12-L12 — public string CategoryStatus {get;private set;}="";
- CategoryLabel · method · L13-L16 — static string CategoryLabel(JsonElement item)
- ParseCategories · method · L17-L46 — internal static NativeCategory[] ParseCategories(JsonElement legacy,JsonElement modern,IEnumerable<NativeDetail> known)
- LoadCategories · method · L47-L47 — public Task LoadCategories(CancellationToken ct)=>LoadCategories(ct,false);
- LoadCategories · method · L48-L72 — internal async Task LoadCategories(CancellationToken ct,bool requireLive)
- Preferred · method · L73-L81 — public static NativeCategory? Preferred(IEnumerable<NativeCategory> available,IEnumerable<NativeDetail> previous)
