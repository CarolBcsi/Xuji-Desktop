using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

// A standalone stdio fixture: no desktop references, pipes, database, or network.
const string protocol = "2026-07-28";
string scenario = Environment.GetEnvironmentVariable("XUJI_MCP_SMOKE_SCENARIO") ?? "ready";
string appVersion = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion!.Split('+')[0];
string? trace = Environment.GetEnvironmentVariable("XUJI_MCP_SMOKE_TRACE");
bool initialized = false;
int queueReads = 0;
string monitorInstance = Guid.NewGuid().ToString("N");
string desktopInstance = Guid.NewGuid().ToString("N");
string startedAt = DateTimeOffset.UtcNow.ToString("O");
object Identity(bool desktop) => new {
    appVersion = !desktop && scenario == "monitor-version" ? "1.1.0" : appVersion,
    buildKind = "fixture",
    processId = desktop ? Environment.ProcessId + 100000 : scenario == "monitor-process" ? Environment.ProcessId + 1 : Environment.ProcessId,
    instanceId = desktop ? desktopInstance : monitorInstance,
    startedAt,
    pipeProtocolVersion = scenario == (desktop ? "live-protocol" : "monitor-protocol") ? "creator-pipe-v0" : "creator-pipe-v1"
};
object Schema(object? properties = null, string[]? required = null) =>
    new { type = "object", properties = properties ?? new { }, required = required ?? [], additionalProperties = false };
object Tool(string name, bool readOnly, object? schema = null, bool destructive = false, bool openWorld = false) =>
    new { name, annotations = new { readOnlyHint = readOnly, destructiveHint = destructive, openWorldHint = openWorld }, inputSchema = schema ?? Schema() };
string[] nativeNames = [
    "use_all_adapted_sources", "list_source_lines", "list_replacement_cleanup", "set_replacement_cleanup", "request_mosaic_redo",
    "get_upload_priority_targets", "set_upload_priority_target",
    "list_sources", "refresh_animeflow_sources", "set_source_network", "set_download_parallelism", "refresh_animeko_sources", "inspect_animeko_catalog", "review_source_hold", "set_source_download", "set_source_enabled", "move_source", "pin_source", "list_blocked_lines", "replace_blocked_lines",
    "get_render_preferences", "set_render_preferences", "get_auto_tail_recipes", "set_auto_tail_recipes", "list_watchlist", "track_bangumi_subject", "set_watch_permission",
    "list_scope_pauses", "set_scope_pause", "set_creator_pause",
    "list_render_tasks", "cancel_render_task", "retry_render_task", "get_creator_account", "list_creator_collections", "list_creator_receipts",
    "inspect_creator_receipt", "inspect_creator_processing", "list_unbound_creator_seasons", "manage_creator_season", "create_creator_season",
    "get_media_paths", "set_media_paths", "list_creator_collection_members", "list_membership_audit", "list_edit_receipts", "list_desktop_pages", "navigate_desktop_page",
    "list_posting_holds", "check_posting_source", "resume_posting_hold",
    "get_desktop_preferences", "set_desktop_preferences", "get_desktop_info", "stop_all_work", "shutdown_desktop"
];
string[] declaredNativeNames = scenario == "native-allowlist-missing" ? nativeNames.Where(name => name != "list_sources").ToArray() : nativeNames;
object unboundSchema = Schema(new {
    offset = new { type = "integer", minimum = 0, maximum = int.MaxValue },
    limit = new { type = "integer", minimum = 1, maximum = 50 }
}, scenario == "unbound-required" ? ["limit"] : ["offset", "limit"]);
object createSchema = scenario == "create-old-schema"
    ? Schema(new { expected_version = new { type = "string" }, show_id = new { type = "string" }, subject_id = new { type = "integer" }, title = new { type = "string" } }, ["expected_version", "show_id", "subject_id", "title"])
    : Schema(new {
        candidate_version = new { type = "string", minLength = 64, maxLength = 64, pattern = "^[A-Fa-f0-9]{64}$" },
        show_id = new { type = "string", minLength = 1, maxLength = 128 },
        subject_id = new { type = "integer", minimum = 1, maximum = int.MaxValue }
    }, ["candidate_version", "show_id", "subject_id"]);
object lifecycle = Schema(new {
    expected_instance_id = new { type="string", pattern="^[0-9a-f]{32}$" },
    expected_revision = new { type="string", pattern="^[0-9A-F]{64}$" }
}, ["expected_instance_id", "expected_revision"]);
object preferences = new {
    type="object", additionalProperties=false, minProperties=2, required=new[]{"expected_version"},
    properties=new {
        expected_version=new{type="string",pattern="^[A-Fa-f0-9]{64}$"},
        startup_page=new{type="string",@enum=new[]{"工作台","多源追番与自动下载","实际逐集进度","B站投稿与扫码登录","剪辑与投稿工具","运行记录","环境与路径","后台渲染"}},
        pinned_pages=new{type="array",maxItems=6,uniqueItems=scenario!="preferences-duplicates"}
    }
};
object NativeTool(string name) => name switch {
    "set_upload_priority_target" => Tool(name, false, Schema(new {
        collection = new { type = "string", minLength = 0, maxLength = 16, pattern = "^(?:[1-9][0-9]{0,15})?$" },
        episode = new { type = "integer", minimum = 0, maximum = 100000 },
        clear = new { type = "boolean" }
    }, scenario == "priority-implicit-clear" ? ["collection", "episode"] : ["collection", "episode", "clear"])),
    "list_unbound_creator_seasons" => Tool(name,true,unboundSchema),
    "manage_creator_season" => Tool(name,false,Schema(new{action=new{@enum=new[]{"add","dissolve","release"}}}),destructive:true),
    "create_creator_season" => Tool(name,false,createSchema,destructive:scenario=="create-destructive"),
    "stop_all_work" or "shutdown_desktop" => Tool(name,false,lifecycle,destructive:name=="shutdown_desktop"&&scenario!="shutdown-unguarded"),
    "set_desktop_preferences" => Tool(name,false,preferences),
    _ => Tool(name,name.StartsWith("list_",StringComparison.Ordinal)||name.StartsWith("get_",StringComparison.Ordinal)||
        name is "inspect_creator_receipt" or "inspect_creator_processing" or "check_posting_source",openWorld:name is "review_source_hold" or "refresh_animeflow_sources" or "refresh_animeko_sources" or "inspect_animeko_catalog" or "inspect_creator_processing")
};
object[] tools = [
    Tool("workflow_status", true), Tool("recent_events", true),
    Tool("queue_snapshot", true, Schema(new {
        item_offset = new { type = "integer" }, item_limit = new { type = "integer", maximum = 20 },
        group_offset = new { type = "integer" }, group_limit = new { type = "integer", maximum = 20 }
    })),
    Tool("set_priority", false), Tool("move_queue_item", false), Tool("park_queue_item", false), Tool("restore_queue_item", false),
    Tool("start_full_workflow", false, openWorld: true), Tool("stop_full_workflow", false),
    ..nativeNames.Where(name => scenario!="native-direct-missing" || name!="review_source_hold").Select(NativeTool),
    Tool("desktop_control", false, Schema(new { operation = new { @enum = declaredNativeNames } })),
    Tool("desktop_operation_status", true, Schema(new { task_id = new { pattern = "^[A-Fa-f0-9]{32}$" } }, ["task_id"]))
];
object Info(bool modern) => new {
    name = scenario == "modern-name" && modern ? "xuji-workflow-monitor" : "xuji-desktop-control",
    version = scenario == (modern ? "modern-version" : "legacy-version") ? "1.1.0" : appVersion
};
object Error(int code) => new { code, message = "Isolated fixture error." };
object ToolResult(object value) => new { isError = false, structuredContent = value, content = Array.Empty<object>() };
object ToolError() => new { isError = true, content = new[] { new { type = "text", text = "Isolated fixture unavailable." } } };
void Reply(JsonNode? id, object? result, object? error = null, bool modern = false, bool discovery = false) {
    JsonNode? payload = JsonSerializer.SerializeToNode(result);
    if (modern && payload is JsonObject obj && scenario != "modern-meta-missing") {
        obj["resultType"] = "complete";
        obj["ttlMs"] = 0;
        obj["cacheScope"] = "private";
        obj["_meta"] = new JsonObject { ["io.modelcontextprotocol/serverInfo"] = JsonSerializer.SerializeToNode(Info(true)) };
        if (scenario != "modern-response-protocol-missing")
            obj["_meta"]!["io.modelcontextprotocol/protocolVersion"] = scenario == "modern-response-protocol" ? "2025-11-25" : protocol;
        if (!discovery && scenario == "modern-list-version")
            obj["_meta"]!["io.modelcontextprotocol/serverInfo"]!["version"] = "1.1.0";
    }
    var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone() };
    reply[error is null ? "result" : "error"] = error is null ? payload : JsonSerializer.SerializeToNode(error);
    Console.WriteLine(reply.ToJsonString());
}
while (Console.ReadLine() is { } line) {
    var request = JsonNode.Parse(line)!;
    if (request["id"] is not { } id) continue;
    string method = request["method"]!.GetValue<string>();
    var parameters = request["params"];
    bool modern = parameters?["_meta"] is JsonObject;
    string? name = parameters?["name"]?.GetValue<string>();
    if (trace is not null) File.AppendAllText(trace, method + " " + name + Environment.NewLine);
    if (request["jsonrpc"]?.GetValue<string>() != "2.0") { Reply(id, null, Error(-32600)); continue; }
    if (method == "initialize") {
        if (parameters?["protocolVersion"]?.GetValue<string>() != "2025-11-25") { Reply(id, null, Error(-32022)); continue; }
        initialized = true;
        Reply(id, new { protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = Info(false) });
        continue;
    }
    if (method == "server/discover") {
        Reply(id, new { supportedVersions = scenario == "protocol-missing" ? Array.Empty<string>() : new[] { scenario == "protocol" ? "2025-11-25" : protocol }, capabilities = new { tools = new { } } }, modern: true, discovery: true);
        continue;
    }
    if (modern && parameters?["_meta"]?["io.modelcontextprotocol/protocolVersion"]?.GetValue<string>() != protocol && scenario != "protocol-ignored") {
        Reply(id, null, Error(-32022)); continue;
    }
    if (!initialized && !modern) { Reply(id, null, Error(-32002)); continue; }
    if (method == "tools/list") { Reply(id, new { tools }, modern: modern); continue; }
    if (method == "ping") { Reply(id, new { }, modern: modern); continue; }
    if (method != "tools/call") { Reply(id, null, Error(-32601)); continue; }
    var input = parameters?["arguments"] as JsonObject;
    object response;
    if (name == "workflow_status" && input?.Count == 0) {
        bool available = scenario is not ("live-unavailable" or "pipe-unavailable");
        response = ToolResult(new {
            monitor = scenario == "monitor-missing" ? null : Identity(false),
            live = new { available, source = scenario == "live-source" ? "persisted" : "live_desktop_pipe", error = available ? null : "Live desktop process unavailable: TimeoutException",
                identity = scenario == "legacy-desktop" || !available ? null : Identity(true) },
            persisted = new { current = false }
        });
    } else if (name == "queue_snapshot" && input?["item_limit"]?.GetValue<int>() is >= 1 and <= 20 &&
        input["group_limit"]?.GetValue<int>() is >= 1 and <= 20 && input.Count == 4) {
        queueReads++;
        bool available = scenario != "queue-unavailable" && scenario != "queue-sync-timeout" && !(scenario == "queue-sync-ready" && queueReads == 1);
        response = scenario is "pipe-unavailable" or "queue-error" ? ToolError() : ToolResult(new {
            available, source = "live_desktop_memory", current = true,
            reason = available ? "" : scenario.StartsWith("queue-sync", StringComparison.Ordinal) ? "账号目录尚未同步完成" : "计划尚不可用",
            totalCount = 0, groupCount = 0,
            itemPage = new { offset = 0, limit = 0, total = 0 }, groupPage = new { offset = 0, limit = 0, total = 0 },
            items = Array.Empty<object>(), groups = Array.Empty<object>()
        });
    } else if (name == "recent_events" && input?["limit"]?.GetValue<int>() <= 50) {
        response = ToolResult(new { events = Array.Empty<object>(), next_after_id = 0 });
    } else if (name == "desktop_operation_status" && input?["task_id"]?.GetValue<string>() == new string('0', 32) && input.Count == 1) {
        response = ToolResult(new { known = false, state = "unknown", needs_recheck = true, resubmitSafe = false });
    } else response = ToolError();
    Reply(id, response, modern: modern);
}
