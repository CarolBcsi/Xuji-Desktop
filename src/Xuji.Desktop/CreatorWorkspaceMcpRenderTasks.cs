using System.IO;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal CreatorReply? HandleMcpRenderTaskControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("list_render_tasks" or "cancel_render_task" or "retry_render_task"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            switch (request.Operation)
            {
                case "list_render_tasks":
                {
                    RequireArguments(request.Arguments, "limit");
                    int limit = RequiredInteger(request.Arguments, "limit", 1, 50);
                    using var db = new Store(RuntimePaths.Database);
                    var rows = db.RenderJobs().OrderByDescending(x => x.Id).Take(limit).Select(SafeRenderTask).ToArray();
                    return Reply(true, "ok", "已读取本机渲染任务；只返回有限字段和文件名。", new
                    {
                        source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                        count = rows.Length, tasks = rows
                    });
                }
                case "cancel_render_task":
                {
                    RequireArguments(request.Arguments, "task_id", "expected_generation", "expected_state");
                    long id = RequiredLong(request.Arguments, "task_id", 1, long.MaxValue);
                    long generation = RequiredLong(request.Arguments, "expected_generation", 0, long.MaxValue);
                    string state = RequiredString(request.Arguments, "expected_state", 32);
                    if (state is not ("queued" or "running"))
                        throw new ArgumentException("expected_state 必须为 queued 或 running。");
                    using var db = new Store(RuntimePaths.Database);
                    var current = FindRenderTask(db, id);
                    RequireExpectedRenderTask(current, generation, state);
                    if (!db.CancelRenderJob(id, generation, state))
                        throw new InvalidOperationException("任务快照已变化。");
                    var after = FindRenderTask(db, id);
                    return Reply(true, "ok", after.State == "cancelled"
                            ? "本机渲染任务已取消。"
                            : "已向正在运行的本机渲染任务发送取消请求；请回查任务状态。",
                        new { operation = "cancel_render_task", cancelRequested = true, task = SafeRenderTask(after) });
                }
                case "retry_render_task":
                {
                    RequireArguments(request.Arguments, "task_id", "expected_generation", "expected_state");
                    long id = RequiredLong(request.Arguments, "task_id", 1, long.MaxValue);
                    long generation = RequiredLong(request.Arguments, "expected_generation", 0, long.MaxValue);
                    string state = RequiredString(request.Arguments, "expected_state", 32);
                    if (state is not ("needs_review" or "cancelled"))
                        throw new ArgumentException("expected_state 必须为 needs_review 或 cancelled。");
                    using var db = new Store(RuntimePaths.Database);
                    var current = FindRenderTask(db, id);
                    RequireExpectedRenderTask(current, generation, state);
                    try
                    {
                        // Existing Store logic rechecks review exclusions, original source identity,
                        // intake origin, input hashes, output path and task snapshot before requeueing.
                        if (!db.RetryRenderJob(id, generation, state))
                            throw new InvalidOperationException("任务快照已变化。");
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                                               UnauthorizedAccessException or ArgumentException)
                    {
                        try
                        {
                            var latest = FindRenderTask(db, id);
                            if (latest != current)
                                return Reply(false, "stale", "渲染任务在核验期间已变化；没有重新入队，请重新读取列表。",
                                    new { operation = "retry_render_task", task = SafeRenderTask(latest) });
                        }
                        catch (ArgumentException)
                        {
                            return Reply(false, "stale", "渲染任务在核验期间已移除；没有重新入队，请重新读取列表。");
                        }
                        return Reply(false, "blocked", "渲染任务未满足重试条件或输入已变化；未重入队。请在本机核对原片、输出和审核状态。");
                    }
                    var after = FindRenderTask(db, id);
                    return Reply(after.State == "queued", after.State == "queued" ? "ok" : "blocked",
                        after.State == "queued" ? "已核验任务输入并重新加入本机渲染队列。" :
                            "重试结果未能确认为 queued；请重新读取渲染任务列表。",
                        new { operation = "retry_render_task", task = SafeRenderTask(after) });
                }
                default:
                    return null;
            }
        }
        catch (ArgumentException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidOperationException)
        {
            return Reply(false, "stale", "渲染任务已变化或当前状态不允许该操作；请重新读取任务列表。未执行操作。");
        }
        catch (IOException)
        {
            return Reply(false, "unavailable", "本机渲染队列无法读取或更新；请核对工作台状态。");
        }
        catch (Exception)
        {
            return Reply(false, "failed", "本机渲染任务操作失败；请重新读取列表确认状态。");
        }
    }

    static RenderJob FindRenderTask(Store db, long id) =>
        db.RenderJobs().SingleOrDefault(x => x.Id == id) ?? throw new ArgumentException("找不到本机渲染任务。");

    static void RequireExpectedRenderTask(RenderJob current, long generation, string state)
    {
        if (current.Generation != generation || !string.Equals(current.State, state, StringComparison.Ordinal))
            throw new InvalidOperationException("任务快照已变化。");
    }

    static object SafeRenderTask(RenderJob job) => new
    {
        id = job.Id,
        show = job.Show,
        state = job.State,
        generation = job.Generation,
        sourceFile = Path.GetFileName(job.Source) ?? string.Empty,
        tailFile = Path.GetFileName(job.Tail) ?? string.Empty,
        outputFile = Path.GetFileName(job.Output) ?? string.Empty,
        hasEvidence = !string.IsNullOrWhiteSpace(job.Evidence),
        errorCategory = SafeRenderErrorCategory(job.Error)
    };

    static string SafeRenderErrorCategory(string error) => error switch
    {
        "" => "",
        "CANCEL_REQUESTED" => "cancelRequested",
        "WORKER_INTERRUPTED" => "workerInterrupted",
        "CANCELLED_OR_STOPPED" => "cancelledOrStopped",
        _ => "detailsRedacted"
    };

    static long RequiredLong(JsonElement args, string name, long min, long max)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out long result) || result < min || result > max)
            throw new ArgumentException(name + " 超出支持范围。");
        return result;
    }
}
