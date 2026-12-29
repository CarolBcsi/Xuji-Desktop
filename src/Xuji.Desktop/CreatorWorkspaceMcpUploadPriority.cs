using System.IO;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel
{
    internal bool HasUploadPriorityOwner(long account) => !closed && account > 0 && uid == account && directory != null;
    internal bool UploadPriorityReadPending => ranking != null || queueEditBusy || RankingFailed;
}

public sealed partial class CreatorWorkspace
{
    async Task<CreatorReply> HandleMcpUploadPriorityAsync(CreatorControlRequest request)
    {
        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0,
                receiptCount, snapshot) { Workflow = CaptureWorkflowRuntime() };

        bool read = request.Operation == "get_upload_priority_targets";
        string collection = "";
        int episode = 0;
        bool clear = false;
        try
        {
            var args = request.Arguments;
            if (read) RequireArguments(args);
            else
            {
                RequireArguments(args, "collection", "episode", "clear");
                collection = RequiredString(args, "collection", 16, allowEmpty: true);
                episode = RequiredInteger(args, "episode", 0, 100000);
                clear = RequiredBoolean(args, "clear");
                // Never trim a malformed ID into a request to clear the entire account.
                if (collection.Length == 0)
                {
                    if (!clear || episode != 0)
                        return Reply(false, "invalid", "仅清空全部优先项时可输入空合集编号，且集数必须为 0。");
                }
                else if (!ArchiveCapture.Id(collection))
                    return Reply(false, "invalid", "请提供不含前导零的十进制合集编号。");
            }
        }
        catch (ArgumentException ex) { return Reply(false, "invalid", ex.Message); }

        var session = client;
        if (session?.Account is not { Uid: > 0 } owner)
            return Reply(false, "loginRequired", "请先登录投稿账号。");
        if (!queue.HasUploadPriorityOwner(owner.Uid) || read && queue.UploadPriorityReadPending)
            return Reply(false, "notSynced", "当前账号的投稿队列尚未就绪，请等待同步完成。");

        try
        {
            if (read) return Reply(true, "ok", "已读取当前账号的本机优先顺序。", queue.UploadPriorityTargets());
            var result = await queue.PrioritizeUploadAsync(collection, episode, clear);
            if (!ReferenceEquals(client, session) || session.Account?.Uid != owner.Uid ||
                !queue.HasUploadPriorityOwner(owner.Uid))
                return Reply(false, "needs_recheck", "投稿账号或队列已切换，请在原账号中重新核对优先顺序。");
            return Reply(result.Ok, result.State, result.Message, result.Ok ? queue.UploadPriorityTargets() : null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or SqliteException or OperationCanceledException)
        {
            return read
                ? Reply(false, "unavailable", "暂时无法读取本机优先顺序。")
                : Reply(false, "needs_recheck", "暂时无法确认优先顺序，请先重新读取本机优先项。");
        }
    }
}
