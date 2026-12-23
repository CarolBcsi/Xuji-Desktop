# src/Xuji.Core/ProofPlatform.cs

- ProofBlock · class · L9-L9 — public sealed record ProofBlock(long Offset,long Length,string Sha);
- ProofPlatform · class · L13-L126 — public static class ProofPlatform
- GetFileInformationByHandle · method · L14-L15 — [DllImport("kernel32.dll",ExactSpelling=true)]
- Invalid · method · L17-L17 — static InvalidDataException Invalid()=>new("本机模拟平台凭据不可读或结构异常，未确认受理。");
- Present · method · L18-L27 — static bool Present(string path)
- Pin · method · L28-L35 — static FileStream Pin(string path,FileShare share)
- Query · method · L36-L81 — static T Query<T>(string database,string table,CancellationToken token,Func<SqliteCommand,T> select)
- Read · method · L82-L106 — public static OfflineReceipt[] Read(string database,string account,string attempt,CancellationToken token=default)=>
- Blocks · method · L107-L125 — public static ProofBlock[] Blocks(string database,string digest,CancellationToken token=default)=>
