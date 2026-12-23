using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    static readonly JsonSerializerOptions McpSourceJson = new(JsonSerializerDefaults.Web);

    internal CreatorReply? HandleMcpSourceControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("list_sources" or "set_source_download" or "set_source_enabled" or
            "move_source" or "pin_source" or "list_blocked_lines" or "replace_blocked_lines"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null, running is not null || controlling,
                submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            switch (request.Operation)
            {
                case "list_sources":
                {
                    RequireArguments(request.Arguments);
                    using var db = new Store(RuntimePaths.Database);
                    var providers = db.SourceProviders();
                    return Reply(true, "ok", "已读取本地来源设置。", new
                    {
                        source = "live_desktop_memory",
                        current = true,
                        observedAt = DateTimeOffset.UtcNow,
                        sources = providers.Select(p => new
                        {
                            id = p.Id, name = p.Name, family = p.Family, rank = p.Rank,
                            enabled = p.Enabled, downloadAllowed = p.DownloadAllowed,
                            profileConfigured = p.Profile is not null, format = p.Format,
                            upstreamVersion = p.UpstreamVersion, hasUpstreamApi = p.UpstreamApi.Length > 0
                        }).ToArray()
                    });
                }
                case "set_source_download":
                {
                    RequireArguments(request.Arguments, "source_id", "allowed");
                    string id = RequiredString(request.Arguments, "source_id", 64);
                    bool allowed = RequiredBoolean(request.Arguments, "allowed");
                    using var db = new Store(RuntimePaths.Database);
                    db.SetSourceDownload(id, allowed);
                    return SourceChangedReply(db, "set_source_download", id);
                }
                case "set_source_enabled":
                {
                    RequireArguments(request.Arguments, "source_id", "enabled");
                    string id = RequiredString(request.Arguments, "source_id", 64);
                    bool enabled = RequiredBoolean(request.Arguments, "enabled");
                    using var db = new Store(RuntimePaths.Database);
                    db.EnableSource(id, enabled);
                    return SourceChangedReply(db, "set_source_enabled", id);
                }
                case "move_source":
                {
                    RequireArguments(request.Arguments, "source_id", "direction");
                    string id = RequiredString(request.Arguments, "source_id", 64);
                    string direction = RequiredString(request.Arguments, "direction", 4);
                    if (direction is not ("up" or "down"))
                        throw new ArgumentException("direction 必须为 up 或 down。");
                    using var db = new Store(RuntimePaths.Database);
                    db.MoveSource(id, direction == "up" ? -1 : 1);
                    return SourceChangedReply(db, "move_source", id);
                }
                case "pin_source":
                {
                    RequireArguments(request.Arguments, "show", "season", "source_id");
                    string show = RequiredString(request.Arguments, "show", 64);
                    int season = RequiredInteger(request.Arguments, "season", 1, 9999);
                    string id = RequiredString(request.Arguments, "source_id", 64, allowEmpty: true);
                    using var db = new Store(RuntimePaths.Database);
                    db.PinSource(show, season, id);
                    return Reply(true, "ok", id.Length == 0 ? "已恢复按来源优先顺序选择。" : "已保存本季固定来源。", new
                    {
                        source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                        show, season, pinnedSource = db.PinnedSource(show, season), sources = SourceSnapshot(db)
                    });
                }
                case "list_blocked_lines":
                {
                    RequireArguments(request.Arguments);
                    var rules = PlaybackLineBlocklist.Read();
                    return Reply(true, "ok", "已读取线路黑名单。", new
                    {
                        source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                        expected_version = BlockedLinesVersion(rules), rules
                    });
                }
                case "replace_blocked_lines":
                {
                    RequireArguments(request.Arguments, "expected_version", "rules");
                    string version = RequiredString(request.Arguments, "expected_version", 64);
                    if (version.Length != 64 || version.Any(c => !Uri.IsHexDigit(c)))
                        throw new ArgumentException("expected_version 必须来自最近一次线路黑名单读取结果。");
                    var rules = ReadBlockedRules(request.Arguments.GetProperty("rules"));
                    var current = PlaybackLineBlocklist.Read();
                    if (!string.Equals(version, BlockedLinesVersion(current), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("线路黑名单已变化，请先重新读取再提交。");
                    PlaybackLineBlocklist.Save(current, rules);
                    var saved = PlaybackLineBlocklist.Read();
                    return Reply(true, "ok", "线路黑名单已保存。", new
                    {
                        source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                        expected_version = BlockedLinesVersion(saved), rules = saved
                    });
                }
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Reply(false, "unavailable", "本地来源或线路黑名单无法读取/保存，请检查本地工作台状态。未确认更改。");
        }
    }

    CreatorReply SourceChangedReply(Store db, string operation, string id)
    {
        var source = db.SourceProviders().Single(x => x.Id == id);
        return new CreatorReply(true, "ok", "来源设置已更新。", client?.Account is not null, slot is not null,
            running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, new
            {
                source = "live_desktop_memory", current = true, operation, observedAt = DateTimeOffset.UtcNow,
                changedSource = source.Id, sources = SourceSnapshot(db)
            }) { Workflow = CaptureWorkflowRuntime() };
    }

    static object[] SourceSnapshot(Store db) => db.SourceProviders().Select(p => (object)new
    {
        id = p.Id, name = p.Name, family = p.Family, rank = p.Rank,
        enabled = p.Enabled, downloadAllowed = p.DownloadAllowed, profileConfigured = p.Profile is not null
    }).ToArray();

    static void RequireArguments(JsonElement arguments, params string[] expected)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("arguments 必须为对象。");
        var allowed = expected.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name))
                throw new ArgumentException("arguments 含有重复或不支持的字段。");
        if (seen.Count != allowed.Count || allowed.Any(key => !seen.Contains(key)))
            throw new ArgumentException("arguments 缺少必需字段。");
    }

    static string RequiredString(JsonElement args, string name, int maxLength, bool allowEmpty = false)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException(name + " 必须为字符串。");
        string result = value.GetString() ?? "";
        if (result.Length > maxLength || (!allowEmpty && string.IsNullOrWhiteSpace(result)) || result.Any(char.IsControl))
            throw new ArgumentException(name + " 内容无效。");
        return result;
    }

    static bool RequiredBoolean(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException(name + " 必须为布尔值。");
        return value.GetBoolean();
    }

    static int RequiredInteger(JsonElement args, string name, int min, int max)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int result) || result < min || result > max)
            throw new ArgumentException(name + $" 必须在 {min}–{max} 之间。");
        return result;
    }

    static PlaybackLineRule[] ReadBlockedRules(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 1024)
            throw new ArgumentException("rules 必须是最多 1024 条的数组。");
        var rules = new List<PlaybackLineRule>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("每条线路黑名单规则必须为对象。");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? source = null, line = null, reason = "";
            foreach (var property in item.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new ArgumentException("线路规则字段不能重复。");
                if (property.Name is not ("source" or "line" or "reason"))
                    throw new ArgumentException("线路规则含有不支持的字段。");
                if (property.Value.ValueKind != JsonValueKind.String)
                    throw new ArgumentException("线路规则字段必须为字符串。");
                string text = property.Value.GetString() ?? "";
                switch (property.Name)
                {
                    case "source": source = text; break;
                    case "line": line = text; break;
                    case "reason": reason = text; break;
                }
            }
            if (source is null || line is null)
                throw new ArgumentException("每条线路规则必须包含 source 和 line。");
            rules.Add(new(source, line, reason));
        }
        return rules.ToArray();
    }

    static string BlockedLinesVersion(PlaybackLineRule[] rules) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules, McpSourceJson)));
}
