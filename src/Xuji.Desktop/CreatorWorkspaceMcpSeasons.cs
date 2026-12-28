using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    // This opaque version binds MCP writes to the exact account directory read by
    // list_creator_collections. It contains no account or media identifiers itself.
    internal static string DirectoryVersion(long uid, CreatorDirectory directory)
    {
        if (uid <= 0) throw new ArgumentOutOfRangeException(nameof(uid));
        ArgumentNullException.ThrowIfNull(directory);
        var material = new
        {
            uid,
            captured = directory.Captured.ToUniversalTime().Ticks,
            directory.Pages,
            videos = directory.Videos
                .OrderBy(x => x.Aid)
                .ThenBy(x => x.Bvid, StringComparer.Ordinal)
                .Select(x => new { x.Aid, x.Bvid, x.Title, x.State, x.Reason })
                .ToArray(),
            seasons = directory.Seasons
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.Title, x.Count, x.State, x.Complete, Members = x.Members.ToArray() })
                .ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(material)));
    }

    internal async Task<CreatorReply?> HandleMcpSeasonControl(CreatorControlRequest request)
    {
        if (request.Operation != "manage_creator_season") return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            RequireArguments(request.Arguments, "action", "expected_version", "collection_id", "aid");
            string rawAction = RequiredString(request.Arguments, "action", 16);
            ManualSeasonAction action = rawAction switch
            {
                "add" => ManualSeasonAction.Add,
                "dissolve" => ManualSeasonAction.Dissolve,
                "release" => ManualSeasonAction.Release,
                _ => throw new ArgumentException("action 必须为 add、dissolve 或 release。")
            };
            string expectedVersion = RequiredString(request.Arguments, "expected_version", 64);
            if (expectedVersion.Length != 64 || expectedVersion.Any(c => !Uri.IsHexDigit(c)))
                throw new ArgumentException("expected_version 必须来自最近一次 list_creator_collections。");
            long collectionId = RequiredLong(request.Arguments, "collection_id", 1, 9_007_199_254_740_991);
            long aid = RequiredLong(request.Arguments, "aid", 0, 9_007_199_254_740_991);
            if (action == ManualSeasonAction.Add && aid == 0 || action == ManualSeasonAction.Dissolve && aid != 0)
                throw new ArgumentException("add 需要正数 aid；dissolve 的 aid 必须为 0；release 使用当前待核记录的 aid。");

            if (closed) return Reply(false, "unavailable", "创作者工作台已关闭。");
            if (slot is not null || running is not null || controlling || waitingForFlow || startRequested || CreatorProfile.Paused)
                return Reply(false, "blocked", "请先停止自动投稿和全流程，再管理合集。");
            var activeClient = client;
            if (activeClient?.Account is not { } owner || activeClient.Directory is not { } directory)
                return Reply(false, "loginRequired", "请先登录并完整同步本人账号。");
            if (!string.Equals(DirectoryState(directory), "current", StringComparison.Ordinal))
                return Reply(false, "stale", "本人账号目录不完整或已过期，请重新同步后再管理合集。");
            if (!ReferenceEquals(activeClient.ObservedDirectory, directory))
                return Reply(false, "stale", "已有更新的合集回读，定点同步完成后才能管理合集。");

            string currentVersion = DirectoryVersion(owner.Uid, directory);
            if (!string.Equals(expectedVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
                return Reply(false, "stale", "账号目录已变化，请重新读取合集列表后再操作。");

            using (var db = new Store(RuntimePaths.Database))
            {
                if (!seasonManagement.SelectForMcp(directory, owner.Uid, db, action, collectionId, aid))
                    return Reply(false, "blocked", "目标合集、稿件或本机暂停记录不在当前完整目录中，请重新读取并核对。");
            }

            string? result = null;
            bool completed = false;
            await Run(async ct =>
            {
                if (!ReferenceEquals(client, activeClient) || activeClient.Account?.Uid != owner.Uid ||
                    !ReferenceEquals(activeClient.Directory, directory) || !ReferenceEquals(activeClient.ObservedDirectory, directory) ||
                    !string.Equals(DirectoryState(directory), "current", StringComparison.Ordinal) ||
                    !string.Equals(DirectoryVersion(owner.Uid, directory), expectedVersion, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("账号或目录在操作开始前已变化。");

                using (var db = new Store(RuntimePaths.Database))
                    if (!seasonManagement.SelectForMcp(directory, owner.Uid, db, action, collectionId, aid))
                        throw new InvalidDataException("目标在操作开始前已变化，请重新读取。");

                result = await seasonManagement.Execute(this, activeClient, action, ct);
                if (!result.StartsWith("已取消", StringComparison.Ordinal) && !CreatorProfile.Paused)
                    await RefreshDirectory(ct, false);
                completed = true;
                status.Text = result;
            });

            if (!completed)
                return Reply(false, "needs_recheck",
                    "合集操作未能确认完成。请重新读取账号目录并检查结果；结果不明时不要重发。");

            bool cancelled = result?.StartsWith("已取消", StringComparison.Ordinal) == true;
            object? snapshot = null;
            if (client?.Account is { } afterOwner && client.Directory is { } afterDirectory && afterOwner.Uid == owner.Uid)
            {
                using var db = new Store(RuntimePaths.Database);
                snapshot = SeasonTargetSnapshot(afterOwner.Uid, afterDirectory, db, collectionId, aid);
            }
            return Reply(!cancelled, cancelled ? "cancelled" : "ok",
                result ?? (cancelled ? "已取消，未修改合集。" : "合集操作已完成。"), snapshot);
        }
        catch (ArgumentException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidOperationException)
        {
            return Reply(false, "blocked", "工作台正在运行其他操作或目标状态已变化；未继续操作。");
        }
        catch (IOException)
        {
            return Reply(false, "unavailable", "本机账号目录或合集状态暂不可读；请重新读取后核对。");
        }
    }

    static object SeasonTargetSnapshot(long uid, CreatorDirectory directory, Store db, long collectionId, long aid)
    {
        var groups = directory.Seasons.Where(x => x.Id == collectionId).Take(2).ToArray();
        var videos = aid > 0 ? directory.Videos.Where(x => x.Aid == aid).Take(2).ToArray() : [];
        var holds = db.ManualSeasonEdits(uid).Where(x => x.Collection == collectionId && x.Aid == aid).Take(2).ToArray();
        var group = groups.Length == 1 ? groups[0] : null;
        var video = videos.Length == 1 ? videos[0] : null;
        int memberIndex = group is not null && aid > 0 ? Array.IndexOf(group.Members, aid) : -1;
        return new
        {
            source = "live_desktop_memory",
            current = true,
            observedAt = DateTimeOffset.UtcNow,
            directoryVersion = DirectoryVersion(uid, directory),
            collection = new
            {
                id = collectionId,
                present = group is not null,
                title = group?.Title,
                state = group?.State,
                complete = group?.Complete,
                memberCount = group?.Members.Length ?? 0,
                aidPresent = memberIndex >= 0,
                aidPosition = memberIndex >= 0 ? memberIndex + 1 : (int?)null
            },
            video = video is null ? null : new
            {
                aid = video.Aid,
                bvid = video.Bvid,
                title = video.Title,
                state = video.State
            },
            manualHoldPending = holds.Length == 1,
            manualHoldAmbiguous = holds.Length > 1
        };
    }
}
