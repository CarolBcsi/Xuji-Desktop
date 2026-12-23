namespace Xuji.Core;
// Local fixture backend only. Its independent database models platform success
// surviving a worker crash before the worker commits its own receipt.
public sealed class DurableOfflinePlatform(string database) : IOfflinePlatform {
 public bool LoseNextResponse {get;set;}
 public int SubmitCalls {get;private set;}
 public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation){
  cancellation.ThrowIfCancellationRequested();SubmitCalls++;
  using var store=new Store(database);var code=store.FixtureQuota(account);
  if(code is -702 or 137022)return Task.FromResult(new OfflineReceipt(account,attempt,code.Value,0,"",DateTimeOffset.UtcNow));
  var receipt=store.CreateFixtureReceipt(account,attempt);
  if(LoseNextResponse){LoseNextResponse=false;throw new IOException("模拟平台持久受理后丢失响应");}
  return Task.FromResult(receipt);
 }
 public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();using var store=new Store(database);var row=store.FindFixtureReceipt(account,attempt);return Task.FromResult(row==null?Array.Empty<OfflineReceipt>():new[]{row});}
}
public sealed partial class Store {
 void InitFixtureReceipts()=>Exec("CREATE TABLE IF NOT EXISTS fixture_receipts(id INTEGER PRIMARY KEY AUTOINCREMENT,account TEXT NOT NULL,attempt TEXT NOT NULL,completed TEXT NOT NULL,UNIQUE(account,attempt));");
 public OfflineReceipt? FindFixtureReceipt(string account,string attempt){InitFixtureReceipts();return ReadFixtureReceipt(account,attempt);}
 OfflineReceipt? ReadFixtureReceipt(string account,string attempt){using var c=Cmd("SELECT id,completed FROM fixture_receipts WHERE account=$0 AND attempt=$1",account,attempt);using var r=c.ExecuteReader();if(!r.Read())return null;var aid=1000000+r.GetInt64(0);return new(account,attempt,0,aid,"BV"+aid.ToString("D10"),DateTimeOffset.Parse(r.GetString(1),System.Globalization.CultureInfo.InvariantCulture));}
 public OfflineReceipt CreateFixtureReceipt(string account,string attempt){ArgumentException.ThrowIfNullOrWhiteSpace(account);ArgumentException.ThrowIfNullOrWhiteSpace(attempt);InitFixtureReceipts();return Atomic(()=>{Exec("INSERT OR IGNORE INTO fixture_receipts(account,attempt,completed) VALUES($0,$1,$2)",account,attempt,DateTimeOffset.UtcNow.ToString("O"));return ReadFixtureReceipt(account,attempt)!;});}
}
