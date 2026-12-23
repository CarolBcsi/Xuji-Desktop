# tests/RenderSpeedCheck/Program.cs

- Meter · class · L62-L64 — sealed class Meter(Stopwatch elapsed) : IProgress<string>
- Report · method · L63-L63 — public void Report(string message)=>Console.WriteLine($"{elapsed.Elapsed.TotalSeconds:F2}s  {message}");
