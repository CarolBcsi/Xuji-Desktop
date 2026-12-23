# src/Xuji.Core/Transfer.cs

- TransferProgress · class · L5-L9 — public sealed record TransferProgress(long RenderId,string State,long Bytes,long Total,long Speed,long Reused,DateTimeOffset Updated)
- Percent · variable · L6-L6 — public double Percent=>Total<=0?0:Bytes==Total&&State=="已传完"?100:Math.Min(99.99,Math.Floor(10000d*Bytes/Total)/100);
- EtaSeconds · variable · L7-L7 — public long? EtaSeconds=>State=="已传完"?0:Speed>0&&State=="传输中"?(long)Math.Ceiling((Total-Bytes)/(double)Speed):null;
- LocalTime · variable · L8-L8 — public string LocalTime=>Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
- Store · class · L10-L115 — public sealed partial class Store
- InitTransfers · method · L11-L16 — void InitTransfers()=>Exec("""
- Transfers · method · L17-L25 — public List<TransferProgress> Transfers()
- RecoverInterruptedTransfers · method · L26-L29 — public void RecoverInterruptedTransfers()
- IsTransferOnly · method · L30-L34 — public bool IsTransferOnly()
- SetTransferOnly · method · L35-L40 — public void SetTransferOnly(bool hold)=>Atomic(()=>
- ReceiveBlock · method · L44-L48 — bool ReceiveBlock(string digest,long offset,ReadOnlySpan<byte> bytes)
- TransferSample · method · L49-L114 — async Task<bool> TransferSample(Delivery d,FileStream stream,long generation,CancellationToken ct)
