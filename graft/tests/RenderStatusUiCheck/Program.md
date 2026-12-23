# tests/RenderStatusUiCheck/Program.cs

- Program · class · L8-L95 — static class Program
- Log · class · L9-L12 — sealed class Log:IProgress<string>
- Messages · variable · L10-L10 — internal List<string> Messages {get;}=[];
- Report · method · L11-L11 — public void Report(string message)=>Messages.Add(message);
- TestClock · class · L13-L17 — sealed class TestClock : TimeProvider
- TimestampFrequency · variable · L15-L15 — public override long TimestampFrequency=>1000;
- GetTimestamp · method · L16-L16 — public override long GetTimestamp()=>counter+=100;
- Check · method · L19-L22 — static void Check(bool ok,string reason)
- Read · method · L23-L26 — static string Read(EncodeProgress meter,string data)
- Main · method · L27-L30 — [STAThread]
- Run · method · L31-L94 — static void Run(string[] args)
