# src/Xuji.Desktop/CreatorWorkspaceMcpRender.cs

- CreatorWorkspace · class · L7-L172 — public sealed partial class CreatorWorkspace
- HandleMcpRenderControlAsync · method · L9-L102 — internal async Task<CreatorReply?> HandleMcpRenderControlAsync(CreatorControlRequest request)
- EnsureMcpConfigurationIdle · method · L104-L113 — void EnsureMcpConfigurationIdle()
- RenderSnapshot · method · L115-L129 — static object RenderSnapshot(RenderPreferences prefs) => new
- TailSnapshot · method · L131-L141 — static object TailSnapshot(AutoTailConfig config) => new
- SafeTailNames · method · L143-L143 — static string[] SafeTailNames(string[] paths) => paths.Select(path => Path.GetFileName(path) ?? string.Empty).ToArray();
- RequiredEnum · method · L145-L151 — static T RequiredEnum<T>(JsonElement args, string name) where T : struct, Enum
- RequiredPathArray · method · L153-L171 — static string[] RequiredPathArray(JsonElement args, string name)
