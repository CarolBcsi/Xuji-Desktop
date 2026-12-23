# src/Xuji.Core/SiteCookieStore.cs

- SiteCookie · class · L7-L7 — public sealed record SiteCookie(string Name,string Value,string Domain,string Path,DateTimeOffset? Expires,bool Secure,bool HttpOnly);
- SiteCookieStore · class · L11-L62 — public static class SiteCookieStore
- Folder · variable · L14-L14 — static string Folder=>System.IO.Path.Combine(RuntimePaths.Data,"site-cookies");
- PathFor · method · L15-L19 — static string PathFor(string host)
- Save · method · L20-L31 — public static void Save(string host,IReadOnlyList<SiteCookie> cookies)
- Valid · method · L32-L36 — static bool Valid(SiteCookie cookie)=>
- Header · method · L37-L53 — public static string Header(Uri uri)
- DomainMatches · method · L54-L60 — static bool DomainMatches(string host,string domain)
- PathMatches · method · L61-L61 — static bool PathMatches(string request,string cookie)=>request==cookie||request.StartsWith(cookie.TrimEnd('/')+"/",StringComparison.Ordinal)||cookie=="/";
