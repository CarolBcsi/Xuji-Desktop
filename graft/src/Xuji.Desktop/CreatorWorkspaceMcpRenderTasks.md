# src/Xuji.Desktop/CreatorWorkspaceMcpRenderTasks.cs

- CreatorWorkspace · class · L7-L154 — public sealed partial class CreatorWorkspace
- HandleMcpRenderTaskControl · method · L9-L114 — internal CreatorReply? HandleMcpRenderTaskControl(CreatorControlRequest request)
- FindRenderTask · method · L116-L117 — static RenderJob FindRenderTask(Store db, long id) =>
- RequireExpectedRenderTask · method · L119-L123 — static void RequireExpectedRenderTask(RenderJob current, long generation, string state)
- SafeRenderTask · method · L125-L136 — static object SafeRenderTask(RenderJob job) => new
- SafeRenderErrorCategory · method · L138-L145 — static string SafeRenderErrorCategory(string error) => error switch
- RequiredLong · method · L147-L153 — static long RequiredLong(JsonElement args, string name, long min, long max)
