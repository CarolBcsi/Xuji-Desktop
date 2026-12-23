# tests/Xuji.Tests/BatchGuardTests.cs

- BatchGuardTests · class · L3-L162 — public static class BatchGuardTests
- CancelProgress · class · L4-L6 — sealed class CancelProgress(CancellationTokenSource token):IProgress<int>
- Report · method · L5-L5 — public void Report(int n){if(n==1)token.Cancel();}
- Run · method · L7-L161 — public static async Task Run(string temp,string ffmpeg,Action<bool,string> check)
