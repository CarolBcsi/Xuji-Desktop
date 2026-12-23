# src/Xuji.Core/MigrationLedger.cs

- LegacyFact · class · L7-L7 — public sealed record LegacyFact(string Kind,string Key,string Source,string Digest,string Detail,bool Orphan);
- LedgerCount · class · L8-L8 — public sealed record LedgerCount(string Kind,int Source,int Target,int New,int Identical,int Conflicts,int Orphans);
- MigrationSource · class · L9-L206 — internal sealed partial class MigrationSource
- Scalar · method · L12-L13 — static string Scalar(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var x)
- Digits · method · L14-L14 — static string Digits(string s)=>s.Length is >0 and <=20&&s.All(char.IsAsciiDigit)?s:"";
- Child · method · L15-L15 — static JsonElement Child(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var x)?x:default;
- Number · method · L16-L16 — static string Number(JsonElement row,string key)=>Digits(Scalar(row,key));
- State · method · L17-L24 — static string State(string status)=>status switch
- ReadLedger · method · L25-L205 — void ReadLedger(string root,Dictionary<string,HashSet<string>> aliases,CancellationToken token)
- Store · class · L208-L217 — public sealed partial class Store
- MigrationLedger · method · L209-L216 — public List<LegacyFact> MigrationLedger()
