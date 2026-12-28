using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal async Task<CreatorReply> TrackBangumiSubject(CreatorControlRequest request)
    {
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        try{
            RequireArguments(request.Arguments,"subject","expected_version");
            if(!JapanSeason.TrySubjectId(RequiredString(request.Arguments,"subject",2048),out var subject))
                return Reply(false,"invalid","请提供 Bangumi 条目编号或条目网址。");
            var version=RequiredString(request.Arguments,"expected_version",64);
            using var db=new Store(RuntimePaths.Database);
            void Check(){
                if(closed||slot!=null||waitingForFlow||db.Control().Intent!="stopped")
                    throw new InvalidOperationException("请先停止全流程，再添加追踪。");
                if(!string.Equals(WatchlistVersion(db.BangumiWatchlist(false)),version,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("名单已变化，请重新读取。");
                db.CheckSubjectSearch();
            }
            Check();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var candidate=await JapanSeason.VerifyAsync(subject,timeout.Token);
            Check();
            if(candidate.Id!=subject)return Reply(false,"unavailable","返回条目与所选编号不一致。");
            var show=db.TrackManualSubject(candidate);
            InvalidateMembershipAudit();
            var rows=db.BangumiWatchlist(false);
            var found=rows.Single(x=>x.Subject==subject&&x.Show==show);
            return Reply(true,"ok","已核对并保存该 Bangumi 条目。原有下载与投稿权限保持不变。",new{
                subjectId=subject,showId=show,name=found.Name,tracking=found.Tracking,download=found.Download,upload=found.Upload,
                expected_version=WatchlistVersion(rows)
            });
        }catch(ArgumentException){return Reply(false,"invalid","请核对条目和名单版本。");}
        catch(InvalidOperationException ex){return Reply(false,"blocked",ex.Message);}
        catch(Exception error)when(error is not OutOfMemoryException){
            return Reply(false,"unavailable","条目资料或名单暂时无法核实，请重新读取追踪名单。");
        }
    }

    internal CreatorReply? HandleMcpWatchlistControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("list_watchlist" or "set_watch_permission"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null, running is not null || controlling,
                submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            using var db = new Store(RuntimePaths.Database);
            if (request.Operation == "list_watchlist")
            {
                RequireArguments(request.Arguments, "offset", "limit");
                int offset = RequiredInteger(request.Arguments, "offset", 0, int.MaxValue);
                int limit = RequiredInteger(request.Arguments, "limit", 1, 50);
                var rows = db.BangumiWatchlist(false);
                return Reply(true, "ok", "已读取 Bangumi 追番名单。", WatchlistSnapshot(rows, offset, limit, db.WatchCounts()));
            }

            RequireArguments(request.Arguments, "expected_version", "show_id", "subject_id", "permission", "enabled");
            string expectedVersion = RequiredString(request.Arguments, "expected_version", 64);
            if (expectedVersion.Length != 64 || expectedVersion.Any(c => !Uri.IsHexDigit(c)))
                throw new ArgumentException("expected_version 必须来自最近一次追番名单读取结果。");
            string showId = RequiredString(request.Arguments, "show_id", 128);
            int subjectId = RequiredInteger(request.Arguments, "subject_id", 0, int.MaxValue);
            string permission = RequiredString(request.Arguments, "permission", 16);
            if (permission is not ("tracking" or "download" or "upload"))
                throw new ArgumentException("permission 必须为 tracking、download 或 upload。");
            bool enabled = RequiredBoolean(request.Arguments, "enabled");
            var rowsBefore = db.BangumiWatchlist(false);
            if (!string.Equals(expectedVersion, WatchlistVersion(rowsBefore), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("追番名单已变化，请先重新读取再提交。");
            var expected = rowsBefore.SingleOrDefault(x => x.Subject == subjectId && x.Show == showId)
                ?? throw new InvalidOperationException("追番条目不存在或已变化，请先刷新名单。");
            if (enabled && db.Control().Intent != "stopped")
                throw new InvalidOperationException("请先全部停止，再开启追踪、下载或投稿权限。");
            db.SetWatchPermission(expected, permission, enabled);
            InvalidateMembershipAudit();
            var rowsAfter = db.BangumiWatchlist(false);
            return Reply(true, "ok", "追番权限已保存。", WatchlistSnapshot(rowsAfter, 0, Math.Min(50, rowsAfter.Length), db.WatchCounts()));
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
        catch (IOException)
        {
            return Reply(false, "unavailable", "追番名单无法读取或保存，请检查本地工作台状态。");
        }
    }

    static object WatchlistSnapshot(BangumiWatchRow[] rows, int offset, int limit, IReadOnlyDictionary<string, WatchCount> counts)
    {
        int start = Math.Min(offset, rows.Length);
        var page = rows.Skip(start).Take(limit).Select(row =>
        {
            counts.TryGetValue(row.Show, out var progress);
            return new
            {
                subjectId = row.Subject, showId = row.Show, name = row.Name,
                tracking = row.Tracking, download = row.Download, upload = row.Upload,
                weekday = row.Weekday, status = row.Status,
                seenEpisodes = progress?.Episodes, updatedThrough = progress?.UpdatedThrough,
                sourceLatest = progress?.SourceLatest, totalEpisodes = progress?.TotalEpisodes,
                totalEstimated = progress?.TotalEstimated
            };
        }).ToArray();
        return new
        {
            source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
            expected_version = WatchlistVersion(rows), total = rows.Length, offset = start, limit,
            has_more = start + page.Length < rows.Length, items = page
        };
    }

    static string WatchlistVersion(IEnumerable<BangumiWatchRow> rows) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows)));
}
