# src/Xuji.Core/CreatorTitleCatalog.cs

- CreatorTitleCatalog · class · L6-L70 — public sealed record CreatorTitleCatalog(TitlePlan[] Plans,TitlePrior[] History)
- FileName · variable · L7-L7 — static string FileName=>Path.Combine(AppContext.BaseDirectory,"creator-titles.json");
- Open · method · L8-L17 — static FileStream Open(string path)
- TextOk · method · L18-L19 — static bool TextOk(string? s)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=512&&!s.Any(char.IsControl)&&
- ValidId · method · L20-L20 — static bool ValidId(string? id)=>id is {Length:>0 and <=16}&&id[0]!='0'&&id.All(char.IsAsciiDigit);
- Validate · method · L21-L28 — static CreatorTitleCatalog Validate(CreatorTitleCatalog? data)
- Load · method · L29-L34 — public static CreatorTitleCatalog Load()
- FromSnapshots · method · L36-L57 — public static CreatorTitleCatalog FromSnapshots(string folder)
- Save · method · L58-L69 — public void Save()
