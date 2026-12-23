# tests/SeasonTrial/Program.cs

- Trial · class · L6-L184 — internal static partial class Trial
- Require · method · L7-L9 — internal static void Require(bool value,string label)
- Log · method · L10-L10 — static void Log(string message)=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
- Main · method · L11-L21 — [STAThread]
- Run · method · L22-L86 — static async Task<int> Run(string[] args)
- Status · class · L87-L89 — sealed class Status(Action<string> write):IProgress<string>
- Report · method · L88-L88 — public void Report(string value){if(!value.Contains("://"))write(value);}
- Prepare · method · L90-L183 — static async Task Prepare(int subject,string ffmpeg,long uid,CreatorDirectory previous,string provider,CancellationToken ct,string[] caption)
