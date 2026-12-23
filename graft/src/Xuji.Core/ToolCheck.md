# src/Xuji.Core/ToolCheck.cs

- ToolPair · class · L7-L7 — public sealed record ToolPair(string Encoder,string Probe,string EncoderHash,string ProbeHash,string LibrariesHash,int Libraries);
- ToolCheckResult · class · L8-L15 — public sealed record ToolCheckResult(ToolPair Pair,DateTimeOffset Time,string State,string Stage,string Advice)
- EncoderVersion · variable · L9-L9 — public string EncoderVersion{get;init;}="";
- ProbeVersion · variable · L10-L10 — public string ProbeVersion{get;init;}="";
- SampleHash · variable · L11-L11 — public string SampleHash{get;init;}="";
- Tracks · variable · L12-L12 — public string Tracks{get;init;}="";
- Frames · variable · L13-L13 — public int Frames{get;init;}
- StatusFor · method · L14-L14 — public string StatusFor(ToolPair? current)=>current==null?"无法复核，须重新选择":Pair!=current?"已过期，路径或文件已变化":State;
- Store · class · L17-L172 — public sealed partial class Store
- ToolFiles · class · L19-L57 — sealed class ToolFiles:IDisposable
- Dispose · method · L21-L21 — public void Dispose(){foreach(var stream in held)stream.Dispose();}
- Read · method · L22-L30 — async Task<string> Read(string path,CancellationToken token)
- ReadPair · method · L31-L56 — public async Task<ToolPair> ReadPair(string encoder,string probe,CancellationToken token)
- InspectToolPair · method · L58-L61 — public static async Task<ToolPair> InspectToolPair(string encoder,string probe,CancellationToken token=default)
- InitToolCheck · method · L63-L63 — void InitToolCheck()=>Exec("CREATE TABLE IF NOT EXISTS tool_check(id INTEGER PRIMARY KEY CHECK(id=1),report TEXT NOT NULL)");
- LastToolCheck · method · L64-L68 — public ToolCheckResult? LastToolCheck()
- RunToolCheck · method · L69-L171 — public async Task<ToolCheckResult> RunToolCheck(ToolPair reviewed,bool confirmed,CancellationToken cancel=default,
