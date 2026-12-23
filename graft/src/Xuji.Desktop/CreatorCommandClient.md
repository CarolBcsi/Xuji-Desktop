# src/Xuji.Desktop/CreatorCommandClient.cs

- CreatorCommandClient · class · L11-L73 — internal static class CreatorCommandClient
- Reply · class · L17-L19 — sealed record Reply(bool Ok,string State,string Message,bool LoggedIn,bool Armed,bool Busy,bool Ready,int Episode,int Receipts,JsonElement? Snapshot,JsonElement? Workflow)
- Extra · variable · L18-L18 — [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}
- Send · method · L21-L25 — internal static async Task<string> Send(string command,CancellationToken token)
- TryValidateReply · method · L27-L30 — internal static bool TryValidateReply(string line)
- SendRaw · method · L32-L72 — internal static async Task<string> SendRaw(string command,CancellationToken token)
