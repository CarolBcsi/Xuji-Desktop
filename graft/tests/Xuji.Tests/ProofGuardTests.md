# tests/Xuji.Tests/ProofGuardTests.cs

- ProofGuardTests · class · L4-L113 — public static class ProofGuardTests
- Inline · class · L5-L7 — sealed class Inline(Action<ProofProgress> callback):IProgress<ProofProgress>
- Report · method · L6-L6 — public void Report(ProofProgress value)=>callback(value);
- Released · method · L8-L13 — static bool Released(string path)
- Denied · method · L14-L17 — static async Task<bool> Denied(Func<Task> operation)
- Cancelled · method · L18-L21 — static async Task<bool> Cancelled(Func<Task> operation)
- Run · method · L23-L112 — public static async Task Run(ProofSandbox box,Action<bool,string> check)
