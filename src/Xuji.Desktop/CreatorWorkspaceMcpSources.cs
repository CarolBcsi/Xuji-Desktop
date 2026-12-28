using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    static readonly JsonSerializerOptions McpSourceJson = new(JsonSerializerDefaults.Web);

    internal async Task<CreatorReply> RefreshAnimeFlowSources(CreatorControlRequest request,System.Net.Http.HttpMessageHandler? transport=null)
    {
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        if(closed||waitingForFlow)return Reply(false,"blocked","工作台正在切换。");
        try{
            RequireArguments(request.Arguments);
            var result=await AnimeFlowUpstreamSync.RunAsync(true,CancellationToken.None,transport);
            return Reply(result.Ok,result.Ok?"ok":result.State,result.Message,result);
        }catch(ArgumentException){return Reply(false,"invalid","此操作不接受自定义参数。");}
        catch(Exception error)when(error is not OutOfMemoryException){
            return Reply(false,"unavailable","上游更新未确认，请用 list_sources 核对本机状态。");
        }
    }

    internal async Task<CreatorReply> AnimekoSourceCommand(CreatorControlRequest request,System.Net.Http.HttpMessageHandler? transport=null)
    {
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        if(closed||waitingForFlow)return Reply(false,"blocked","工作台正在切换。");
        try{
            if(request.Operation=="refresh_animeko_sources"){
                RequireArguments(request.Arguments);
                var status=await AnimekoUpstreamSync.RunAsync(true,CancellationToken.None,transport);
                return Reply(status.Ok,status.Ok?"ok":status.State,status.Message,status);
            }
            RequireArguments(request.Arguments,"show","season","source_id");
            string show=RequiredString(request.Arguments,"show",64);
            int season=RequiredInteger(request.Arguments,"season",1,9999);
            string sourceId=RequiredString(request.Arguments,"source_id",64);
            var result=await Task.Run(async()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.ProbeAnimekoAsync(show,season,sourceId,CancellationToken.None,transport).ConfigureAwait(false);
            });
            return Reply(true,"ok",result.Status,result);
        }catch(ArgumentException){return Reply(false,"invalid","请使用 list_sources 和追番库中的本地编号。");}
        catch(InvalidOperationException error){return Reply(false,"blocked",error.Message);}
        catch(Exception error)when(error is not OutOfMemoryException){
            return Reply(false,"unavailable","Animeko 查集或订阅未更新，保留已有记录。");
        }
    }

    internal async Task<CreatorReply> ReviewSourceHold(CreatorControlRequest request,System.Net.Http.HttpMessageHandler? transport=null)
    {
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        if(closed||waitingForFlow)return Reply(false,"blocked","工作台正在切换，保留暂停。");
        try{
            RequireArguments(request.Arguments,"source_id","host","expected_held_since");
            string id=RequiredString(request.Arguments,"source_id",64);
            string host=RequiredString(request.Arguments,"host",253);
            long since=RequiredLong(request.Arguments,"expected_held_since",1,253402300799);
            using var db=new Store(RuntimePaths.Database);
            var result=await db.ReviewSourceHoldAsync(id,host,since,CancellationToken.None,transport);
            return Reply(result.Resumed,result.Resumed?"ok":"blocked",result.Message,result);
        }catch(ArgumentException){return Reply(false,"invalid","请使用 list_sources 中同一来源的编号、主机和暂停时间。");}
        catch(InvalidOperationException error){return Reply(false,"blocked",error.Message);}
        catch(Exception error)when(error is not OutOfMemoryException){
            return Reply(false,"unavailable","目录复核未确认，请从 list_sources 重新读取当前状态。");
        }
    }

    internal CreatorReply? HandleMcpSourceControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("list_sources" or "list_source_lines" or "use_all_adapted_sources" or "set_source_download" or "set_source_enabled" or
            "move_source" or "pin_source" or "list_blocked_lines" or "replace_blocked_lines" or "set_source_network" or "set_download_parallelism"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null, running is not null || controlling,
                submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            switch (request.Operation)
            {
                case "list_source_lines": return InspectSourceLines(request);
                case "use_all_adapted_sources":
                {
                    RequireArguments(request.Arguments,"enabled");
                    bool enabled=RequiredBoolean(request.Arguments,"enabled");
                    if(closed||waitingForFlow||running!=null||controlling)
                        return Reply(false,"blocked","工作台正在切换或执行任务，请全部停止后再调整来源。");
                    using var db=new Store(RuntimePaths.Database);
                    var displayed=db.SourceProviders();
                    var active=db.SourcePoolActive();
                    bool changed=db.UseAllAdaptedSources(enabled,displayed,active);
                    var configured=db.SourceProviders();
                    return Reply(true,"ok",enabled?"已启用全部适配来源，保留单站关闭与暂停。":
                        "已停止自动纳入新来源，保留各站当前设置。",new{
                        source="live_desktop_memory",current=true,observedAt=DateTimeOffset.UtcNow,
                        changed,sourcePoolActive=db.SourcePoolActive(),
                        granted=configured.Count(x=>x.Enabled&&x.DownloadAllowed&&Store.WatchSupported(x.Id)),
                        catalogs=configured.Count(x=>!x.SupportsDownload&&x.Enabled&&x.CanLookup),
                        sources=SourceSnapshot(configured)
                    });
                }
                case "list_sources":
                {
                    RequireArguments(request.Arguments);
                    using var db = new Store(RuntimePaths.Database);
                    var providers = db.SourceProviders();
                    var adapted=db.SourcePoolCandidates(providers);
                    var hostStatuses = db.WatchHostStatuses();
                    var peers=db.PeerDirectory(providers,hostStatuses.Where(h=>h.Held).Select(h=>h.Host).ToArray());
                    var matching = providers.ToDictionary(p => p.Id,
                        p => Store.WatchCatalogHost(p) is {} catalog
                            ? hostStatuses.Where(h => Store.WatchHostPaused([h.Host],catalog)).ToArray()
                            : Array.Empty<WatchHostStatus>());
                    return Reply(true, "ok", "已读取本地来源设置。", new
                    {
                        source = "live_desktop_memory",
                        current = true,
                        observedAt = DateTimeOffset.UtcNow,
                        sourceNetwork = SourceNetwork.Mode,
                        parallelSegments = SourceNetwork.SegmentParallelism,
                        sourcePoolActive = db.SourcePoolActive(),
                        sourcePoolEligible = adapted.Count,
                        mikanCatalog = db.MikanStatus(),
                        animekoSyncRunning = AnimekoUpstreamSync.IsRunning,
                        animekoSync = db.AnimekoSyncStatus(),
                        aniChCatalog = db.AniChCatalogStatus(),
                        aniChLatest = db.AniChLastUpdate(),
                        animeFlowSyncRunning = AnimeFlowUpstreamSync.IsRunning,
                        animeFlowSync = db.AnimeFlowSyncStatus(),
                        animeFlowCoverage = AnimeFlowCoverage.Read(providers),
                        // A media CDN is not necessarily the catalogue server.
                        // Keep its hold visible without inventing an owner.
                        otherHostHolds = hostStatuses.Where(h => h.Held &&
                            !matching.Values.Any(hosts => hosts.Contains(h))).ToArray(),
                        sources = providers.Select(p => new
                        {
                            id = p.Id, name = p.Name, family = p.Family, rank = p.Rank,
                            enabled = p.Enabled, downloadAllowed = p.DownloadAllowed,
                            poolEligible = adapted.Contains(p.Id), peer = peers.GetValueOrDefault(p.Id),
                            watchSupported = Store.WatchSupported(p.Id),
                            catalogHeld = matching[p.Id].Any(h => h.Held),
                            catalogDiagnostics = matching[p.Id],
                            profileConfigured = p.Profile is not null, format = p.Format,
                            metadataOnly = !p.SupportsDownload, catalogSupported = p.CanLookup, subscriptionState = p.SubscriptionState,
                            upstreamVersion = p.UpstreamVersion, hasUpstreamApi = p.UpstreamApi.Length > 0,
                            animeFlowAdapter = p.AnimeFlowAdapter,
                            activeSearchVersion = p.ActiveSearchVersion
                        }).ToArray()
                    });
                }
                case "set_download_parallelism":
                {
                    RequireArguments(request.Arguments,"parallel_segments");
                    int value=RequiredInteger(request.Arguments,"parallel_segments",1,4);
                    if(SourceNetwork.SegmentParallelism!=value)SourceNetwork.SegmentParallelism=value;
                    return Reply(true,"ok","后续分片下载使用新的并发数。",new{parallelSegments=SourceNetwork.SegmentParallelism});
                }
                case "set_source_network":
                {
                    RequireArguments(request.Arguments,"mode");
                    string mode=RequiredString(request.Arguments,"mode",4);
                    if(mode is not ("自动" or "系统代理" or "直连"))throw new ArgumentException();
                    if(SourceNetwork.Mode!=mode)SourceNetwork.Mode=mode;
                    return Reply(true,"ok","仅更新来源网络，账号和系统设置保持原样。",new{sourceNetwork=SourceNetwork.Mode});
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
                        show, season, pinnedSource = db.PinnedSource(show, season), sources = SourceSnapshot(db.SourceProviders())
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
        var configured=db.SourceProviders();
        var source = configured.Single(x => x.Id == id);
        return new CreatorReply(true, "ok", "来源设置已更新。", client?.Account is not null, slot is not null,
            running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, new
            {
                source = "live_desktop_memory", current = true, operation, observedAt = DateTimeOffset.UtcNow,
                changedSource = source.Id, sources = SourceSnapshot(configured)
            }) { Workflow = CaptureWorkflowRuntime() };
    }

    static object[] SourceSnapshot(SourceProvider[] configured) => configured.Select(p => (object)new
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
