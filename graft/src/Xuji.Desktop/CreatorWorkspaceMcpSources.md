# src/Xuji.Desktop/CreatorWorkspaceMcpSources.cs

- CreatorWorkspace · class · L8-L221 — public sealed partial class CreatorWorkspace
- HandleMcpSourceControl · method · L12-L129 — internal CreatorReply? HandleMcpSourceControl(CreatorControlRequest request)
- SourceChangedReply · method · L131-L140 — CreatorReply SourceChangedReply(Store db, string operation, string id)
- SourceSnapshot · method · L142-L146 — static object[] SourceSnapshot(Store db) => db.SourceProviders().Select(p => (object)new
- RequireArguments · method · L148-L159 — static void RequireArguments(JsonElement arguments, params string[] expected)
- RequiredString · method · L161-L169 — static string RequiredString(JsonElement args, string name, int maxLength, bool allowEmpty = false)
- RequiredBoolean · method · L171-L176 — static bool RequiredBoolean(JsonElement args, string name)
- RequiredInteger · method · L178-L184 — static int RequiredInteger(JsonElement args, string name, int min, int max)
- ReadBlockedRules · method · L186-L217 — static PlaybackLineRule[] ReadBlockedRules(JsonElement value)
- BlockedLinesVersion · method · L219-L220 — static string BlockedLinesVersion(PlaybackLineRule[] rules) =>
