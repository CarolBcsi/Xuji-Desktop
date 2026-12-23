# tests/Xuji.Tests/ProofSandbox.cs

- ProofSandbox · class · L7-L98 — public sealed class ProofSandbox:IDisposable
- Db · variable · L10-L10 — public Store Db=>sandbox.Db;
- Database · variable · L11-L11 — public string Database=>sandbox.Database;
- Platform · variable · L12-L12 — public string Platform=>Database+".simulated-platform.db";
- Output · variable · L13-L13 — public string Output {get;}
- Input · variable · L14-L14 — public string Input {get;}
- Tail · variable · L15-L15 — public string Tail=>sandbox.Tail;
- Submission · variable · L16-L16 — public SubmissionRow Submission {get;}
- ProofSandbox · method · L18-L35 — ProofSandbox(ReceiveSandbox receive)
- Create · method · L37-L64 — public static async Task<ProofSandbox> Create(string temp,string fixture,string worker,string ffmpeg)
- RunWorker · method · L66-L95 — static async Task RunWorker(ReceiveSandbox receive,string worker,CancellationToken ct)
- Dispose · method · L97-L97 — public void Dispose()=>sandbox.Dispose();
