# src/Xuji.Core/EnvironmentCheck.cs

- HealthItem · class · L2-L4 — public sealed record HealthItem(string Name,bool Found,string Detail,string Action)
- Status · variable · L3-L3 — public string Status=>Found?"已定位":"待检查";
- EnvironmentCheck · class · L5-L41 — public static class EnvironmentCheck
- Local · method · L7-L8 — static bool Local(string? path)=>!string.IsNullOrEmpty(path)&&Path.IsPathFullyQualified(path)&&
- Pair · method · L9-L10 — public static bool Pair(string path)=>Local(path)&&Path.GetFileName(path).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)
- Read · method · L11-L40 — public static List<HealthItem> Read(string? legacy,string? encoder,string data)
- Store · class · L42-L57 — public sealed partial class Store
- InitTools · method · L43-L43 — void InitTools()=>Exec("CREATE TABLE IF NOT EXISTS tool_settings(id INTEGER PRIMARY KEY CHECK(id=1),encoder TEXT NOT NULL)");
- ConfiguredEncoder · method · L44-L46 — public string? ConfiguredEncoder()
- ConfigureEncoder · method · L47-L47 — public void ConfigureEncoder(string? encoder)=>SaveEncoder(encoder,null);
- SaveEncoder · method · L48-L56 — void SaveEncoder(string? encoder,Action? confirm)
