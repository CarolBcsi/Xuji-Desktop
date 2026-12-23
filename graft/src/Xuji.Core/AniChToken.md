# src/Xuji.Core/AniChToken.cs

- AniChToken · class · L8-L80 — internal static class AniChToken
- Valid · method · L12-L14 — static bool Valid(string token,string user)=>
- Protect · method · L16-L21 — public static string Protect(string token,string user)
- Open · method · L23-L38 — public static string Open(string stored,string user)
- Blob · struct · L40-L41 — [StructLayout(LayoutKind.Sequential)]
- CryptProtectData · method · L42-L45 — [DllImport("crypt32.dll",ExactSpelling=true)]
- CryptUnprotectData · method · L46-L49 — [DllImport("crypt32.dll",ExactSpelling=true)]
- LocalFree · method · L50-L51 — [DllImport("kernel32.dll",ExactSpelling=true)]
- Transform · method · L53-L79 — static byte[] Transform(byte[] bytes,string user,bool protect)
