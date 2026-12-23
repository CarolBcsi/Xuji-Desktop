# tests/RepairMediaCheck/Program.cs

- RepairCheck · class · L6-L184 — internal static partial class RepairCheck
- Log · method · L7-L9 — static void Log(string s)
- Feedback · class · L10-L12 — sealed class Feedback:IProgress<string>
- Report · method · L11-L11 — public void Report(string message)=>Log(message);
- Require · method · L13-L15 — static void Require(bool ok,string message)
- Short · method · L16-L17 — static string Short(Exception e)=>e is InvalidDataException or InvalidOperationException or IOException&&!e.Message.Contains("://")?
- Main · method · L18-L29 — [STAThread]
- Execute · method · L30-L183 — static async Task<int> Execute(string[] args)
