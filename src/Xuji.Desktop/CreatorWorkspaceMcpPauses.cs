using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal CreatorReply? HandleMcpPauseControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("list_scope_pauses" or "set_scope_pause" or "set_creator_pause")) return null;
        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };
        try
        {
            if (request.Operation == "set_creator_pause")
            {
                RequireArguments(request.Arguments, "paused");
                bool paused = RequiredBoolean(request.Arguments, "paused");
                if (paused) { profile.Pause(); CancelAutomation(); }
                else profile.ContinueManually();
                Controls();
                return Reply(true, "ok", paused ? "账号自动化已暂停。" : "账号自动化暂停已解除。",
                    new { creatorPaused = CreatorProfile.Paused, observedAt = DateTimeOffset.UtcNow });
            }
            using var db = new Store(RuntimePaths.Database);
            if (request.Operation == "list_scope_pauses")
            {
                RequireArguments(request.Arguments);
                return Reply(true, "ok", "已读取本地流程暂停状态。", new
                {
                    scopes = db.Pauses().Select(x => new { scope = x.Scope, key = x.Key, paused = x.Paused }).ToArray(),
                    creatorPaused = CreatorProfile.Paused, observedAt = DateTimeOffset.UtcNow
                });
            }
            RequireArguments(request.Arguments, "scope", "key", "paused");
            string scope = RequiredString(request.Arguments, "scope", 16);
            string key = RequiredString(request.Arguments, "key", 128, allowEmpty: true);
            bool value = RequiredBoolean(request.Arguments, "paused");
            db.SetScopePaused(scope, key, value);
            if(value)RevokeInterruptedFlow();
            bool uploadOnly=scope=="upload"&&ChangePostingScope(value);
            InvalidateMembershipAudit();
            Controls();
            return Reply(true, "ok", uploadOnly&&value?UploadOnlyPause:value ? "流程范围已暂停。" : "流程范围已恢复。", new
            {
                scope, key, paused = value,
                scopes = db.Pauses().Select(x => new { scope = x.Scope, key = x.Key, paused = x.Paused }).ToArray(),
                observedAt = DateTimeOffset.UtcNow
            });
        }
        catch (ArgumentException ex) { return Reply(false, "invalid", ex.Message); }
        catch (InvalidOperationException ex) { return Reply(false, "blocked", ex.Message); }
        catch (IOException) { return Reply(false, "unavailable", "暂停状态无法读取或保存。"); }
    }
}
