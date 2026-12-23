# src/Xuji.Core/RuntimePaths.cs

- RuntimePaths · class · L7-L39 — public static class RuntimePaths
- TestDirectory · variable · L8-L8 — internal static string? TestDirectory {get;set;}
- IsInstalled · variable · L9-L9 — internal static bool IsInstalled=>TestDirectory==null&&Seed!=null;
- Data · variable · L12-L12 — public static string Data => TestDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji",Seed==null?"OfflinePreview":"Studio");
- InitializeStudio · method · L13-L30 — public static void InitializeStudio()
- Database · variable · L31-L31 — public static string Database => Path.Combine(Data,"offline.db");
- Pipe · method · L32-L32 — public static string Pipe(string db)=>"xuji-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(db).ToUpperInvariant())))[..20];
- Send · method · L33-L38 — public static async Task<string> Send(string db,string command)
