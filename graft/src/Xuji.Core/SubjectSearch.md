# src/Xuji.Core/SubjectSearch.cs

- SubjectHit · class · L8-L10 — public sealed record SubjectHit(BangumiEntry Entry,string Date)
- Format · variable · L9-L9 — public string Format{get;init;}="";
- SubjectPage · class · L11-L11 — public sealed record SubjectPage(SubjectHit[] Items,int Total,int Page);
- SubjectSearch · class · L14-L89 — public static class SubjectSearch
- FindAsync · method · L21-L22 — public static Task<SubjectPage> FindAsync(string name,int year,int quarter,int page,CancellationToken token=default)
- Read · method · L24-L88 — internal static async Task<SubjectPage> Read(HttpClient client,string name,int year,int quarter,int page,CancellationToken token)
- Store · class · L91-L126 — public sealed partial class Store
- CheckSubjectSearch · method · L92-L96 — public void CheckSubjectSearch()
- AcceptSubjectSearch · method · L100-L125 — public string AcceptSubjectSearch(BangumiEntry entry,ShowRow? associate)
