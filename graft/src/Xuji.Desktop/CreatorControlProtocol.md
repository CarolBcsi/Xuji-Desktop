# src/Xuji.Desktop/CreatorControlProtocol.cs

- CreatorControlRequest · class · L7-L7 — internal sealed record CreatorControlRequest(string Operation,JsonElement Arguments);
- CreatorControlProtocol · class · L10-L66 — internal static class CreatorControlProtocol
- IsKnownOperation · method · L26-L26 — internal static bool IsKnownOperation(string operation)=>Operations.Contains(operation);
- OperationNames · method · L27-L27 — internal static string[] OperationNames()=>Operations.Order(StringComparer.Ordinal).ToArray();
- Encode · method · L29-L43 — internal static string Encode(string operation,JsonElement arguments)
- TryParse · method · L45-L65 — internal static bool TryParse(string command,out CreatorControlRequest? request)
