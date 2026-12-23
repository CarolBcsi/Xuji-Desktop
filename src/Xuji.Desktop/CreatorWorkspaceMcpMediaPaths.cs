using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal CreatorReply? HandleMcpMediaPathControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("get_media_paths" or "set_media_paths")) return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0,
                receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            if (request.Operation == "get_media_paths")
            {
                RequireArguments(request.Arguments);
                var folders = MediaLibraryPaths.ReadForEdit();
                return Reply(true, "ok", "已读取下载与出片目录。", Snapshot(folders));
            }

            RequireArguments(request.Arguments, "expected_version", "download", "output");
            EnsureMcpConfigurationIdle();

            string expectedVersion = RequiredString(request.Arguments, "expected_version", 64);
            if (expectedVersion.Length != 64 || expectedVersion.Any(c => !Uri.IsHexDigit(c)))
                throw new ArgumentException("expected_version 必须来自最近一次 get_media_paths。");

            string download = RequiredString(request.Arguments, "download", 1024);
            string output = RequiredString(request.Arguments, "output", 1024);
            var expected = MediaLibraryPaths.ReadForEdit();
            if (!string.Equals(Version(expected), expectedVersion, StringComparison.OrdinalIgnoreCase))
                return Reply(false, "stale", "媒体目录设置已变化，请重新读取后再修改。", Snapshot(expected));

            var value = MediaLibraryPaths.Normalize(new MediaFolders(download, output));
            if (value == expected)
                return Reply(true, "ok", "媒体目录未变化。", Snapshot(expected));

            using (var db = new Store(RuntimePaths.Database))
                MediaLibraryPaths.Save(db, expected, value);

            var saved = MediaLibraryPaths.ReadForEdit();
            if (saved != value)
                return Reply(false, "needs_recheck", "媒体目录保存后读回结果不一致；请重新读取设置确认，不要直接重发。",
                    Snapshot(saved));

            return Reply(true, "ok", "下载与出片目录已保存并完成定点读回。", Snapshot(saved));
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Reply(false, "needs_recheck", "目录操作未能确认完成；请重新读取媒体目录状态后再决定是否重试。");
        }
    }

    static object Snapshot(MediaFolders folders) => new
    {
        source = "live_desktop_memory",
        current = true,
        observedAt = DateTimeOffset.UtcNow,
        expected_version = Version(folders),
        download = folders.Download,
        output = folders.Output
    };

    static string Version(MediaFolders folders)
    {
        byte[] value = JsonSerializer.SerializeToUtf8Bytes(new[] { folders.Download, folders.Output });
        return Convert.ToHexString(SHA256.HashData(value));
    }
}
