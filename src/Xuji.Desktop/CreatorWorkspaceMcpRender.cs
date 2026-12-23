using System.IO;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal async Task<CreatorReply?> HandleMcpRenderControlAsync(CreatorControlRequest request)
    {
        if (request.Operation is not ("get_render_preferences" or "set_render_preferences" or
            "get_auto_tail_recipes" or "set_auto_tail_recipes"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            switch (request.Operation)
            {
                case "get_render_preferences":
                {
                    RequireArguments(request.Arguments);
                    using var db = new Store(RuntimePaths.Database);
                    return Reply(true, "ok", "已读取当前新任务出片设置。", RenderSnapshot(db.GetRenderPreferences()));
                }
                case "set_render_preferences":
                {
                    RequireArguments(request.Arguments, "route", "speed", "factor", "prefer_copy");
                    EnsureMcpConfigurationIdle();
                    var route = RequiredEnum<RenderRoute>(request.Arguments, "route");
                    var speed = RequiredEnum<RenderSpeed>(request.Arguments, "speed");
                    int factor = RequiredInteger(request.Arguments, "factor", 1, 51);
                    bool preferCopy = RequiredBoolean(request.Arguments, "prefer_copy");
                    using var db = new Store(RuntimePaths.Database);
                    var edited = new RenderPreferences(preferCopy, factor)
                    {
                        Route = route,
                        Speed = speed,
                        Timeline = TimelineRecipe.Short
                    };
                    db.SetRenderPreferences(edited);
                    return Reply(true, "ok", "新任务出片设置已保存；已排队和重试任务的冻结设置不会改变。",
                        RenderSnapshot(db.GetRenderPreferences()));
                }
                case "get_auto_tail_recipes":
                {
                    RequireArguments(request.Arguments);
                    var saved = AutoTailSettings.Read();
                    return Reply(true, "ok", "已读取自动拼接方案。", TailSnapshot(saved));
                }
                case "set_auto_tail_recipes":
                {
                    RequireArguments(request.Arguments, "expected_version", "quick", "first", "second");
                    EnsureMcpConfigurationIdle();
                    string expectedVersion = RequiredString(request.Arguments, "expected_version", 64, allowEmpty: true);
                    string[] quick = RequiredPathArray(request.Arguments, "quick");
                    string[] first = RequiredPathArray(request.Arguments, "first");
                    string[] second = RequiredPathArray(request.Arguments, "second");
                    var expected = AutoTailSettings.Read();
                    if (!string.Equals(expected.Version, expectedVersion, StringComparison.Ordinal))
                        throw new InvalidOperationException("自动拼接设置已变化，请先重新读取再保存。");
                    var edited = expected with { Quick = quick, First = first, Second = second };
                    var saved = await AutoTailSettings.SaveAsync(expected, edited).ConfigureAwait(true);
                    return Reply(true, "ok", "自动拼接方案已核验并保存。", TailSnapshot(saved));
                }
                default:
                    return null;
            }
        }
        catch (ArgumentException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidDataException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Reply(false, "blocked", ex.Message);
        }
        catch (OperationCanceledException)
        {
            return Reply(false, "cancelled", "操作已取消；请重新读取设置确认当前状态。");
        }
        catch (IOException)
        {
            return Reply(false, "unavailable", "本地出片设置无法读取或保存，请检查工作台和本机文件状态。更改未确认。");
        }
        catch (UnauthorizedAccessException)
        {
            return Reply(false, "unavailable", "无权访问本地出片设置或素材。更改未确认。");
        }
        catch (Exception)
        {
            return Reply(false, "failed", "本地出片设置操作失败。请重新读取设置确认当前状态；更改未确认。");
        }
    }

    void EnsureMcpConfigurationIdle()
    {
        if (closed)
            throw new InvalidOperationException("工作台已关闭，不能修改出片设置。");
        if (slot is not null || running is not null || controlling || waitingForFlow || startRequested)
            throw new InvalidOperationException("请先停止自动任务和全流程，再修改出片设置。");
        using var db = new Store(RuntimePaths.Database);
        if (db.Control().Intent != "stopped")
            throw new InvalidOperationException("请先全部停止，再修改出片设置。");
    }

    static object RenderSnapshot(RenderPreferences prefs) => new
    {
        source = "live_desktop_memory",
        current = true,
        observedAt = DateTimeOffset.UtcNow,
        route = prefs.Route.ToString(),
        routeLabel = prefs.Route.Label(),
        speed = prefs.Speed.ToString(),
        speedLabel = prefs.Speed.Label(),
        factor = prefs.Factor,
        quality = prefs.Route == RenderRoute.Nvenc ? RenderRoutes.NvencLabel(prefs.Factor) : $"CRF {prefs.Factor}",
        preferCopy = prefs.PreferCopy,
        timeline = prefs.Timeline.ToString(),
        description = prefs.Description()
    };

    static object TailSnapshot(AutoTailConfig config) => new
    {
        source = "live_desktop_memory",
        current = true,
        observedAt = DateTimeOffset.UtcNow,
        version = config.Version,
        maxSegmentsPerRecipe = AutoTailSettings.MaxSegments,
        quick = SafeTailNames(config.Quick),
        first = SafeTailNames(config.First),
        second = SafeTailNames(config.Second)
    };

    static string[] SafeTailNames(string[] paths) => paths.Select(path => Path.GetFileName(path) ?? string.Empty).ToArray();

    static T RequiredEnum<T>(JsonElement args, string name) where T : struct, Enum
    {
        string raw = RequiredString(args, name, 32);
        if (!Enum.TryParse(raw, true, out T result) || !Enum.IsDefined(result))
            throw new ArgumentException(name + " 不是受支持的设置值。");
        return result;
    }

    static string[] RequiredPathArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new ArgumentException(name + " 必须是 MP4 完整路径数组。");
        if (value.GetArrayLength() > AutoTailSettings.MaxSegments)
            throw new ArgumentException(name + $" 最多允许 {AutoTailSettings.MaxSegments} 段素材。");
        var paths = new string[value.GetArrayLength()];
        int index = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new ArgumentException(name + " 中的每项都必须是文件路径字符串。");
            string path = item.GetString() ?? "";
            if (path.Length is 0 or > 1024 || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path))
                throw new ArgumentException(name + " 含有无效的本机完整路径。");
            paths[index++] = path;
        }
        return paths;
    }
}
