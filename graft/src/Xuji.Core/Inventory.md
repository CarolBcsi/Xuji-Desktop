# src/Xuji.Core/Inventory.cs

- AssetPreview · class · L6-L8 — public sealed record AssetPreview(string Name,long Size,string Target,string Status,string Digest="",bool Copy=false)
- Protection · variable · L7-L7 — public string Protection{get;init;}="";
- Inventory · class · L9-L149 — public static class Inventory
- Number · method · L15-L47 — static int Number(string text)
- Version · method · L48-L63 — static string? Version(string rest)
- Parse · method · L64-L101 — static AssetPreview Parse(string name,long length)
- Media · method · L102-L102 — static bool Media(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".mkv";
- Scan · method · L103-L103 — public static Task<List<AssetPreview>> Scan(string folder,CancellationToken token)=>ScanDirectory(folder,null,token);
- EnsureUnambiguous · method · L105-L115 — public static async Task EnsureUnambiguous(string path,CancellationToken token=default)
- ScanDirectory · method · L116-L148 — static async Task<List<AssetPreview>> ScanDirectory(string folder,string? only,CancellationToken token)
