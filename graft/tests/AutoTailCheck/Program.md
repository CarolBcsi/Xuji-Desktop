# tests/AutoTailCheck/Program.cs

- Program · class · L4-L155 — static class Program
- Check · method · L6-L9 — static void Check(bool ok,string text)
- Report · method · L10-L10 — sealed class Reporter(Action<string> write):IProgress<string>{public void Report(string text)=>write(text);}
- Reporter · class · L10-L10 — sealed class Reporter(Action<string> write):IProgress<string>{public void Report(string text)=>write(text);}
- Reject · method · L11-L17 — static async Task Reject(Func<Task> action,string term,string text)
- Main · method · L18-L31 — static async Task Main(string[] args)
- Run · method · L32-L154 — static async Task Run(string root,string ff)
