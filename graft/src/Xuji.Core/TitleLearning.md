# src/Xuji.Core/TitleLearning.cs

- TitleEvidence · class · L9-L10 — public sealed record TitleEvidence(string Site,string Id,int Season,string Before,string After,
- Store · class · L12-L149 — public sealed partial class Store
- InitTitles · method · L13-L19 — void InitTitles()=>Exec("""
- TitleKey · method · L20-L21 — internal static string TitleKey(string title)=>string.Concat(title.Normalize(NormalizationForm.FormKC)
- TitleHistory · method · L23-L31 — public List<TitleEvidence> TitleHistory()
- ProtectedTitles · method · L32-L48 — public string[] ProtectedTitles(string id)
- TitleParts · method · L50-L52 — static string[] TitleParts(string title)=>Regex.Matches(title.Normalize(NormalizationForm.FormKC).ToUpperInvariant(),
- WithFormerTitle · method · L54-L67 — static string WithFormerTitle(string json,string old)
- OtherTitleOwner · method · L69-L87 — bool OtherTitleOwner(string site,SiteDetail detail,string name)
- ObserveTitle · method · L90-L148 — void ObserveTitle(string site,SiteDetail detail,DateTimeOffset captured,DateTimeOffset now,bool conflict=false)
