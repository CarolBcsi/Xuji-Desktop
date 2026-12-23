# src/Xuji.Core/DurableOfflinePlatform.cs

- DurableOfflinePlatform · class · L4-L16 — public sealed class DurableOfflinePlatform(string database) : IOfflinePlatform
- LoseNextResponse · variable · L5-L5 — public bool LoseNextResponse {get;set;}
- SubmitCalls · variable · L6-L6 — public int SubmitCalls {get;private set;}
- Submit · method · L7-L14 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation)
- Find · method · L15-L15 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();using var store=new Store(database);var row=store.FindFixtureReceipt(account,attempt);return Task.FromResult(row==null?Array.Empty<OfflineReceipt>():new[]{row});}
- Store · class · L17-L22 — public sealed partial class Store
- InitFixtureReceipts · method · L18-L18 — void InitFixtureReceipts()=>Exec("CREATE TABLE IF NOT EXISTS fixture_receipts(id INTEGER PRIMARY KEY AUTOINCREMENT,account TEXT NOT NULL,attempt TEXT NOT NULL,completed TEXT NOT NULL,UNIQUE(account,attempt));");
- FindFixtureReceipt · method · L19-L19 — public OfflineReceipt? FindFixtureReceipt(string account,string attempt){InitFixtureReceipts();return ReadFixtureReceipt(account,attempt);}
- ReadFixtureReceipt · method · L20-L20 — OfflineReceipt? ReadFixtureReceipt(string account,string attempt){using var c=Cmd("SELECT id,completed FROM fixture_receipts WHERE account=$0 AND attempt=$1",account,attempt);using var r=c.ExecuteReader();if(!r.Read())return null;var aid=1000000+r.GetInt64(0);return new(account,attempt,0,aid,"BV"+aid.ToString("D10"),DateTimeOffset.Parse(r.GetString(1),System.Globalization.CultureInfo.InvariantCulture));}
- CreateFixtureReceipt · method · L21-L21 — public OfflineReceipt CreateFixtureReceipt(string account,string attempt){ArgumentException.ThrowIfNullOrWhiteSpace(account);ArgumentException.ThrowIfNullOrWhiteSpace(attempt);InitFixtureReceipts();return Atomic(()=>{Exec("INSERT OR IGNORE INTO fixture_receipts(account,attempt,completed) VALUES($0,$1,$2)",account,attempt,DateTimeOffset.UtcNow.ToString("O"));return ReadFixtureReceipt(account,attempt)!;});}
