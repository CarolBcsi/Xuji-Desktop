# tests/Xuji.Tests/MirrorCrashTests.cs

- MirrorCrashTests · class · L6-L113 — public static class MirrorCrashTests
- Crash · enum · L7-L7 — enum Crash { Prefix, BrokenPrefix, StaleTag, CompletePart, BadComplete, Orphan, Published, CorruptFinal }
- Key · method · L8-L8 — static string Key(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
- Run · method · L9-L112 — public static async Task Run(string temp,string ffmpeg,Action<bool,string> check)
