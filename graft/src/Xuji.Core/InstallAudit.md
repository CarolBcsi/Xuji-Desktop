# src/Xuji.Core/InstallAudit.cs

- InstallRow · class · L7-L7 — public sealed record InstallRow(string Module,string Path,string Result,string Advice);
- InstallCheck · class · L8-L12 — public sealed record InstallCheck(string Version,string Package,string PackageHash,int Count,int Matched,InstallRow[] Rows,string Stamp)
- Clean · variable · L9-L9 — public bool Clean=>Rows.All(x=>x.Module=="版本对比")&&Count==Matched;
- Summary · variable · L10-L11 — public string Summary=>$"本机 {Version} · 一致 {Matched}/{Count} · 异常 {Rows.Count(x=>x.Module!="版本对比")}"+
- InstallAudit · class · L16-L169 — public static class InstallAudit
- Entry · class · L18-L18 — sealed record Entry(string Path,string SHA256);
- Release · class · L19-L19 — sealed record Release(string Version,Entry[] Files);
- Digest · method · L23-L23 — static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
- Local · method · L24-L32 — static string Local(string path)
- Small · method · L33-L37 — static byte[] Small(string path,int limit=1024*1024)
- Index · method · L38-L49 — static Dictionary<string,string> Index(IEnumerable<Entry> entries)
- ReadVersion · method · L50-L54 — static string ReadVersion(string version)
- Hash · method · L55-L58 — static async Task<string> Hash(string path,CancellationToken token)
- Module · method · L59-L60 — static string Module(string name)=>name.StartsWith(@"worker\",StringComparison.OrdinalIgnoreCase)?"后台":
- Scan · method · L61-L143 — public static async Task<InstallCheck> Scan(string root,string version,string? msi,CancellationToken token)
- WriteReport · method · L144-L168 — public static async Task<string> WriteReport(string root,string version,string? msi,InstallCheck shown,string data,CancellationToken token)
