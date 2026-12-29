using Microsoft.Data.Sqlite;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xuji.Core;

namespace Xuji.Desktop;

/// <summary>A bounded MCP stdio endpoint for live workflow observation and controlled desktop actions.</summary>
internal static class CreatorMcpServer {
    const int MaxLine=64*1024;
    const string Version="2026-07-28";
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly Regex AbsolutePath=new(@"(?<![A-Za-z0-9])(?:[A-Za-z]:[\\/]|\\\\)[^\r\n\t""<>|]{1,220}",RegexOptions.Compiled);
    static readonly Regex AccountId=new(@"\b(?:uid\s*[:=]?\s*)?\d{8,20}\b",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    static readonly Regex VideoId=new(@"\b(?:av\d{4,}|BV[A-Za-z0-9]{8,})\b",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    static readonly Regex CredentialPattern=new(@"(?i)\b(cookie|set-cookie|authorization|bearer|token|access[_-]?key|secret|session|csrf|password)\b\s*[:=]\s*[^\s,;]+",RegexOptions.Compiled);
    static readonly Regex SensitiveQuery=new(@"(?i)([?&](?:access_token|refresh_token|token|key|auth|authorization|cookie|session|csrf)=)[^&#\s]+",RegexOptions.Compiled);
    static readonly CreatorMcpOperationRegistry OperationRegistry=new();

    internal static async Task<int> Run(){
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true),false,4096,leaveOpen:true);
        var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false),4096,leaveOpen:true){AutoFlush=true};
        bool initialized=false;
        try{
            while(true){
                var line=ReadLine(input);
                if(line==null)return 0;
                if(line.Length>MaxLine){Write(output,Error(null,-32600,"Request line exceeds 64 KiB."));continue;}
                JsonDocument document;
                try{document=JsonDocument.Parse(line,new JsonDocumentOptions{MaxDepth=16});}
                catch(JsonException){Write(output,Error(null,-32700,"Invalid JSON."));continue;}
                using(document){
                    var root=document.RootElement;
                    if(root.ValueKind!=JsonValueKind.Object){Write(output,Error(null,-32600,"Invalid JSON-RPC request."));continue;}
                    if(!root.TryGetProperty("method",out var methodElement)||methodElement.ValueKind!=JsonValueKind.String){
                        Write(output,Error(root.TryGetProperty("id",out var badId)?badId.Clone():null,-32600,"Invalid JSON-RPC request."));continue;
                    }
                    string method=methodElement.GetString()!;
                    bool hasId=root.TryGetProperty("id",out var id);
                    JsonElement? requestId=hasId?id.Clone():null;
                    if(!hasId)continue;
                    if(id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)){Write(output,Error(requestId,-32600,"Request id must be a string or number."));continue;}
                    if(!root.TryGetProperty("jsonrpc",out var rpc)||rpc.ValueKind!=JsonValueKind.String||rpc.GetString()!="2.0"){
                        Write(output,Error(requestId,-32600,"jsonrpc must be 2.0."));continue;
                    }
                    if(method.StartsWith("notifications/",StringComparison.Ordinal))continue;
                    if(method=="initialize"){
                        if(!root.TryGetProperty("params",out var p)||p.ValueKind!=JsonValueKind.Object||!p.TryGetProperty("protocolVersion",out var pv)||pv.ValueKind!=JsonValueKind.String){
                            Write(output,Error(requestId,-32602,"initialize requires params.protocolVersion as a string."));continue;
                        }
                        string requested=pv.GetString()!;
                        if(requested is not ("2025-11-25" or "2025-06-18" or "2025-03-26" or "2024-11-05")){Write(output,Error(requestId,-32022,"Unsupported protocol version.",new{supported=new[]{Version,"2025-11-25","2025-06-18","2025-03-26","2024-11-05"},requested}));continue;}
                        initialized=true;
                        Write(output,Success(requestId,new{protocolVersion=requested,capabilities=new{tools=new{}},serverInfo=ServerInfo()}));
                        continue;
                    }
                    if(method=="server/discover"){
                        Write(output,Success(requestId,new{supportedVersions=new[]{Version},capabilities=new{tools=new{}},instructions="Observe the live desktop, manage allow-listed local settings and queue items, request or stop the full workflow, and request supported collection actions through native account gates and confirmations. Consult desktop_capabilities for exact coverage; unlisted actions are unavailable."},true));
                        continue;
                    }
                    bool modern=TryModernMeta(root,out string? requestedVersion);
                    if(modern&&requestedVersion!=Version){Write(output,Error(requestId,-32022,"Unsupported protocol version.",new{supported=new[]{Version},requested=requestedVersion}));continue;}
                    if(method=="ping"){Write(output,Success(requestId,new{}));continue;}
                    if(!initialized&&!modern){Write(output,Error(requestId,-32002,"Use server/discover metadata or the legacy initialize handshake."));continue;}
                    if(method=="tools/list"){
                        Write(output,Success(requestId,new{tools=ToolDefinitions()},modern));
                        continue;
                    }
                    if(method=="tools/call"){
                        if(!root.TryGetProperty("params",out var args)||args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("name",out var nameElement)||nameElement.ValueKind!=JsonValueKind.String){
                            Write(output,Error(requestId,-32602,"Missing tool name."));continue;
                        }
                        string name=nameElement.GetString()!;
                        try{
                            if(name=="workflow_status")ValidateNoArguments(args);
                            object result=name switch{
                                "workflow_status"=>await StatusAsync(),
                                "recent_events"=>ReadEvents(Arguments(args)),
                                "queue_snapshot"=>await QueueSnapshotAsync(QueueArguments(args)),
                                "desktop_operation_status"=>ReadOperationStatus(args),
                                "start_full_workflow" or "stop_full_workflow"=>
                                    await QueueMutationAsync(BuildWorkflowCommand(name,args)),
                                "desktop_capabilities"=>DesktopCapabilities(),
                                "desktop_control"=>await DesktopControlCallAsync(args),
                                _ when CreatorControlProtocol.IsKnownOperation(name)=>
                                    name is "manage_creator_season" or "create_creator_season"
                                        ?StartTrackedOperation(name,BuildDesktopOperationCommand(name,args))
                                        :await QueueMutationAsync(BuildDesktopOperationCommand(name,args),includeSnapshot:true),
                                "set_priority" or "move_queue_item" or "park_queue_item" or "restore_queue_item"=>
                                    await QueueMutationAsync(BuildQueueMutationCommand(name,args)),
                                _=>throw new McpCallException("Unknown tool.")
                            };
                            Write(output,Success(requestId,new{content=new[]{new{type="text",text=JsonSerializer.Serialize(result,Json)}},structuredContent=result,isError=false},modern));
                        }catch(McpCallException ex){Write(output,Success(requestId,new{isError=true,content=new[]{new{type="text",text=ex.Message}}},modern));}
                        catch(Exception ex) when(ex is IOException or TimeoutException or InvalidDataException or SqliteException or UnauthorizedAccessException){
                            Write(output,Success(requestId,new{isError=true,content=new[]{new{type="text",text="Monitor source unavailable: "+ex.GetType().Name}}},modern));
                        }
                        catch(Exception ex){
                            Write(output,Success(requestId,new{isError=true,content=new[]{new{type="text",text="Monitor request failed: "+ex.GetType().Name}}},modern));
                        }
                        continue;
                    }
                    Write(output,Error(requestId,-32601,"Method not found."));
                }
            }
        }catch(DecoderFallbackException){return 2;}
    }

    static object[] ToolDefinitions()=>[
        new{name="workflow_status",description="Read the live status of the already-running Xuji desktop posting workspace and a separately labeled persisted snapshot. Never starts, stops, or changes work.",annotations=new{readOnlyHint=true,idempotentHint=true},inputSchema=new{type="object",properties=new{},additionalProperties=false}},
        new{name="recent_events",description="Read a bounded page of persisted local workflow event metadata. Details are clipped and local paths, account identifiers, video IDs, and credential patterns are redacted.",annotations=new{readOnlyHint=true,idempotentHint=true},inputSchema=new{type="object",properties=new{after_id=new{type="integer",minimum=0,description="Return events after this ID; omit or use 0 for the newest page."},limit=new{type="integer",minimum=1,maximum=50,description="Maximum rows, default 30."}},additionalProperties=false}},
        new{name="queue_snapshot",description="Read independently paged sections of the complete plan and final upload order from the running desktop's current in-memory queue. Includes parked items and blocking reasons; does not change work. Editable rows include a short-lived opaque controlKey. Each page is capped at 20 rows.",annotations=new{readOnlyHint=true,idempotentHint=true},inputSchema=new{type="object",properties=new{item_offset=new{type="integer",minimum=0,description="Zero-based plan-row offset."},item_limit=new{type="integer",minimum=1,maximum=20,description="Maximum plan rows, default 20."},group_offset=new{type="integer",minimum=0,description="Zero-based show-group offset."},group_limit=new{type="integer",minimum=1,maximum=20,description="Maximum show groups, default 20."}},additionalProperties=false}},
        new{name="desktop_operation_status",description="Read the status of a confirmation-gated operation started by this MCP process. If the task is unknown or needs_recheck, inspect the live desktop before deciding whether to submit again.",annotations=new{readOnlyHint=true,idempotentHint=true},inputSchema=ObjectSchema(Props(("task_id",StringSchema(32,32,"^[A-Fa-f0-9]{32}$"))),"task_id")},
        new{name="set_priority",description="Change the local automatic-upload priority for future queue selection. Use normal, gaps, or repairs. Rejected while the workflow or configuration is locked; does not publish anything.",annotations=new{readOnlyHint=false,idempotentHint=true,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{priority=new{type="string",@enum=new[]{"normal","gaps","repairs"},description="Local priority preference."}},required=new[]{"priority"},additionalProperties=false}},
        new{name="move_queue_item",description="Move one unstarted item exactly one position up or down in the saved local upload order. Use both opaque controlKeys from the latest queue snapshot; active, stale, or non-adjacent items are rejected. Does not publish anything.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{item_key=new{type="string",minLength=24,maxLength=24,pattern="^[A-Za-z0-9_-]{24}$",description="Opaque controlKey of the item to move."},neighbor_key=new{type="string",minLength=24,maxLength=24,pattern="^[A-Za-z0-9_-]{24}$",description="Opaque controlKey of the adjacent item currently in the target position."},direction=new{type="string",@enum=new[]{"up","down"}}},required=new[]{"item_key","neighbor_key","direction"},additionalProperties=false}},
        new{name="park_queue_item",description="Remove one unstarted item from the local automatic-upload order. The item remains in the parked list and can be restored. Use a controlKey from the latest queue snapshot; does not delete or publish anything.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{item_key=new{type="string",minLength=24,maxLength=24,pattern="^[A-Za-z0-9_-]{24}$",description="Opaque controlKey of a queued, unstarted item."}},required=new[]{"item_key"},additionalProperties=false}},
        new{name="restore_queue_item",description="Restore one parked item to the end of the local automatic-upload order. Use a controlKey from the latest queue snapshot; does not delete or publish anything.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{item_key=new{type="string",minLength=24,maxLength=24,pattern="^[A-Za-z0-9_-]{24}$",description="Opaque controlKey of a parked item."}},required=new[]{"item_key"},additionalProperties=false}},
        new{name="start_full_workflow",description="Start the Bangumi full workflow through the loaded desktop. MCP performs the same account, binding, permission, media and pause checks as the UI and arms the native automation gate without a duplicate confirmation dialog. This start does not grant deletion. Use set_replacement_cleanup only after a separate explicit decision for this run.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=true},inputSchema=new{type="object",properties=new{},additionalProperties=false}},
        new{name="stop_full_workflow",description="Stop or cancel the active Bangumi full-workflow request through the desktop's normal cancellation path. Already published posts are not withdrawn.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{},additionalProperties=false}}
        ,new{name="desktop_capabilities",description="List the controlled desktop operations available through this MCP build and whether they are local-only or may affect the account. This does not change work.",annotations=new{readOnlyHint=true,idempotentHint=true},inputSchema=new{type="object",properties=new{},additionalProperties=false}}
        ,..NativeDesktopTools()
        ,new{name="desktop_control",description="Backward-compatible envelope for allow-listed native desktop operations. Prefer the individually named tools, which expose each operation's exact input schema. Arbitrary commands, file paths and raw network calls are rejected.",annotations=new{readOnlyHint=false,idempotentHint=false,destructiveHint=false,openWorldHint=false},inputSchema=new{type="object",properties=new{operation=new{type="string",@enum=CreatorControlProtocol.OperationNames()},arguments=new{type="object"}},required=new[]{"operation","arguments"},additionalProperties=false}}
    ];

    sealed record DesktopTool(string Name,string Description,bool ReadOnly,object Schema,string Scope="local",bool ChangesAccount=false,bool Destructive=false,bool OpenWorld=false);
    static object[] NativeDesktopTools()=>NativeDesktopToolSpecs().Select(tool=>(object)new{
        name=tool.Name,description=tool.Description,
        annotations=new{readOnlyHint=tool.ReadOnly,idempotentHint=tool.ReadOnly,destructiveHint=tool.Destructive,openWorldHint=tool.OpenWorld},
        inputSchema=tool.Schema
    }).ToArray();
    static DesktopTool[] NativeDesktopToolSpecs()=>[
        new("get_upload_priority_targets","Read the signed-in desktop queue's local upload priorities. Episode 0 covers a whole collection. Does not start a workflow or contact the platform.",true,ObjectSchema(),"account"),
        new("set_upload_priority_target","Change only the signed-in desktop queue's local selection order. Use the positive decimal collection ID as a string. Episode 0 means the whole collection. Set clear=true to remove that exact target. Only collection=\"\", episode=0, clear=true clears all local targets. Does not authorize, start or submit uploads.",false,
            ObjectSchema(Props(("collection",StringSchema(0,16,"^(?:[1-9][0-9]{0,15})?$")),("episode",IntegerSchema(0,100000)),("clear",BoolSchema())),"collection","episode","clear"),"account"),
        new("get_desktop_info","Read the actual loaded desktop identity, native local task observations and persisted control with a revision. Does not create a workspace or start login.",true,ObjectSchema()),
        new("stop_all_work","Request native stop of local work and the Worker using a fresh desktop instance and revision. Returns observed stop boundaries; cancellation does not prove in-flight I/O or remote receipt completion.",false,LifecycleMutationSchema()),
        new("shutdown_desktop","Request native stop and exit after the reply is flushed. Requires a fresh desktop instance and revision; accepted is distinct from observed process exit. Never kills a process.",false,LifecycleMutationSchema(),Destructive:true),
        new("list_desktop_pages","List native desktop pages, exact current page and navigation revision.",true,ObjectSchema()),
        new("navigate_desktop_page","Select one native page from list_desktop_pages while preserving the active account and workflow.",false,
            ObjectSchema(Props(("page_key",StringSchema(min:1,max:64))),"page_key")),
        new("get_desktop_preferences","Read local desktop appearance and layout with expected_version.",true,ObjectSchema()),
        new("set_desktop_preferences","Patch local desktop appearance and layout using the latest expected_version. Requires at least one setting field.",false,DesktopPreferencesSchema()),
        new("get_media_paths","Read the saved download and output folders and their version. This settings tool intentionally returns the configured full local paths.",true,ObjectSchema()),
        new("set_media_paths","Save separate download and output folders through the native stopped-workflow gate. Requires the version from get_media_paths; C drive, linked and overlapping folders are rejected. Returns the saved settings readback.",false,ObjectSchema(Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("download",StringSchema(min:1,max:1024)),("output",StringSchema(min:1,max:1024))),"expected_version","download","output")),
        new("list_creator_collection_members","Read the observed member order of one collection. Reports directory age, completeness, episode conflicts and subtitle labels in the collection name, member name and submission title. Compares text only. No refresh, sorting or account changes.",true,ObjectSchema(Props(("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"collection_id","offset","limit"),"account"),
        new("list_membership_audit","Read the desktop's cached account-wide collection audit and summary without a platform request. Filter by state (public_unassigned includes non-targets), actual or target collection_id, aid, or query. A stale or incomplete directory does not establish missing membership.",true,
            ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50)),("state",StringEnum(CreatorControlProtocol.MembershipAuditStates())),
                ("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("aid",IntegerSchema(1,9_007_199_254_740_991)),("query",StringSchema(max:128))),"offset","limit"),"account"),
        new("list_replacement_cleanup","Read this run's replacement cleanup choice and same-episode replacement pairs, with reasons, platform refusals and pending checks. Local read only.",true,ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit"),"account"),
        new("set_replacement_cleanup","Enable or disable removal of replaced originals for this run only. Requires the current run revision and explicit confirmation. Old posts are eligible only after their unique replacement is publicly verified, in its collection and ordered. Enabling can lead to irreversible account changes.",false,ObjectSchema(Props(("expected_revision",StringSchema(32,32,"^[A-Fa-f0-9]{32}$")),("enabled",BoolSchema()),("confirm",BoolSchema())),"expected_revision","enabled","confirm"),"account",true,true,true),
        new("list_edit_receipts","Read live original-edit activity and this account's local edit receipts, including historical confirmed replacements. Acknowledgement, same-AID CID confirmation and traffic recovery are separate. No platform requests or writes. Executable means matched in the active local repair queue, not accepted by the platform.",true,
            ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50)),("state",StringEnum(CreatorControlProtocol.EditReceiptStates())),
                ("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("aid",IntegerSchema(1,9_007_199_254_740_991))),"offset","limit"),"account"),
        new("list_posting_holds","List local episode or series holds and explicitly confirmed removed originals for the current creator. Returns scope IDs, permission status and the version for local recovery. Does not access the platform.",true,
            ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit"),"account"),
        new("request_mosaic_redo","Queue local review copies only for explicitly requested held episodes using current settings. Requires expected_version from list_posting_holds and comma-separated episode numbers. Never replaces originals, releases holds or posts.",false,
            ObjectSchema(Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("episodes",StringSchema(1,143,"^[1-9][0-9]{0,4}(,[1-9][0-9]{0,4}){0,23}$")),("scan_hashes",StringSchema(64,1559,"^[A-Fa-f0-9]{64}(,[A-Fa-f0-9]{64}){0,23}$")),("confirm",BoolSchema())),"expected_version","collection_id","episodes","confirm"),"account"),
        new("check_posting_source","For a series stop, pass aid=0 plus a positive episode to check a local episode that has never been submitted. Check a selected episode's local source and receipt after stopping the workflow. Use IDs and expected_version from list_posting_holds. Returns an opaque source_version for this exact file; no upload, recovery or permission change.",true,PostingHoldSchema(false),"account"),
        new("resume_posting_hold","Confirm local recovery of one explicitly selected episode or series from list_posting_holds. Requires stopped workflow. For an episode, pass source_version from check_posting_source. Only to restore a whole series, set both episode and aid to 0 and omit source_version. For an unposted single episode under a series stop set episode>0, aid=0, mode=split and provide source_version. This does not enable the series. A normal series recovery preserves single-episode stops. An eligible stopped episode in split mode can be queued alone while the series stays off. Use mode normal without split, or mode split with target_seconds, jitter_seconds, tail and tail_index (0 for recipe, 1-based for a configured file). Optional part_tails overrides the default by 1-based part number, tail and tail_index. Never starts uploading.",false,PostingHoldSchema(true),"account"),
        new("list_sources","Read configured local media sources, their download eligibility and last verified AnimeFlow update.",true,ObjectSchema()),
        new("set_source_network","Change the application catalog and download network preference. No system settings, account login or permissions are changed.",false,
            ObjectSchema(Props(("mode",StringEnum("自动","系统代理","直连"))),"mode")),
        new("set_download_parallelism","Set the number of concurrent media segments for subsequent downloads. Default 4, range 1 to 4. Never initiates a download.",false,
            ObjectSchema(Props(("parallel_segments",IntegerSchema(1,4))),"parallel_segments")),
        new("refresh_animeko_sources","Refresh both fixed Animeko catalogs. Previous rules stay on a partial failure. Does not import request headers, change order or grant download access.",false,ObjectSchema(),OpenWorld:true),
        new("inspect_animeko_catalog","Check an enabled Animeko directory for one tracked show and season. Reuses recent results and records only matched episode numbers. Never starts downloads.",false,
            ObjectSchema(Props(("show",StringSchema(min:1,max:64)),("season",IntegerSchema(1,9999)),("source_id",StringSchema(min:1,max:64))),"show","season","source_id"),OpenWorld:true),
        new("refresh_animeflow_sources","Check the fixed public AnimeFlow index and refresh compatible search fields. Keeps local rules, order and permissions. New sources stay disabled. Cannot change request URLs or run upstream code.",false,ObjectSchema(),OpenWorld:true),
        new("review_source_hold","Check one previously enabled and authorized catalog using its built-in read-only lookup. Use id, host and heldSinceUnix from list_sources. Releases only the matching hour-old hold after a valid response and schedules affected shows. Never authorizes a source or clears media hosts.",false,
            ObjectSchema(Props(("source_id",StringSchema(min:1,max:64)),("host",StringSchema(min:1,max:253)),("expected_held_since",IntegerSchema(1,253402300799))),"source_id","host","expected_held_since"),OpenWorld:true),
        new("set_source_download","Change whether one configured source may be used for downloads.",false,ObjectSchema(Props(("source_id",StringSchema(min:1,max:64)),("allowed",BoolSchema())),"source_id","allowed")),
        new("set_source_enabled","Enable or disable one configured local media source.",false,ObjectSchema(Props(("source_id",StringSchema(min:1,max:64)),("enabled",BoolSchema())),"source_id","enabled")),
        new("move_source","Move one configured source up or down in local priority order.",false,ObjectSchema(Props(("source_id",StringSchema(min:1,max:64)),("direction",StringEnum("up","down"))),"source_id","direction")),
        new("pin_source","Pin or clear the preferred source for one show and season. An empty source_id clears the pin.",false,ObjectSchema(Props(("show",StringSchema(min:1,max:64)),("season",IntegerSchema(1,9999)),("source_id",StringSchema(max:64))),"show","season","source_id")),
        new("use_all_adapted_sources","Enable the configured pool of supported upstream catalogs and trusted automatic download adapters. Requires a stopped queue. Disabling stops automatic expansion without revoking individual permissions.",false,
            ObjectSchema(Props(("enabled",BoolSchema())),"enabled")),
        new("list_source_lines","Read up to 50 results per page. The latest 2,000 inspections plus up to 1,024 older confirmed ad detections (latest per source and line) include subtitles, sample counts, timestamps and current block status. Use total for pagination. No requests to providers.",true,
            ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit")),
        new("list_blocked_lines","Read the local playback-line blocklist and its version for a safe replacement.",true,ObjectSchema()),
        new("replace_blocked_lines","Replace the local playback-line blocklist using the expected version returned by list_blocked_lines.",false,ObjectSchema(Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("rules",ArraySchema(ObjectSchema(Props(("source",StringSchema()),("line",StringSchema()),("reason",StringSchema())),"source","line"),1024))),"expected_version","rules")),
        new("get_render_preferences","Read default render preferences for new tasks.",true,ObjectSchema()),
        new("set_render_preferences","Set the local default render route, speed, quality factor and copy preference for new tasks.",false,ObjectSchema(Props(("route",StringEnum("Standard","Vulkan","Resolve","Nvenc")),("speed",StringEnum("Balanced","Fast","Quality")),("factor",IntegerSchema(1,51)),("prefer_copy",BoolSchema())),"route","speed","factor","prefer_copy")),
        new("get_auto_tail_recipes","Read the local automatic-tail media recipes. Returned file names omit full local paths.",true,ObjectSchema()),
        new("set_auto_tail_recipes","Replace the quick, first-stage and second-stage local tail media lists using the version returned by get_auto_tail_recipes.",false,ObjectSchema(Props(("expected_version",StringSchema(max:64)),("quick",ArraySchema(StringSchema(min:1,max:1024),50)),("first",ArraySchema(StringSchema(min:1,max:1024),50)),("second",ArraySchema(StringSchema(min:1,max:1024),50))),"expected_version","quick","first","second")),
        new("track_bangumi_subject","Add a specific Bangumi subject to the local watchlist by ID or URL, regardless of its country tag. Requires a stopped workflow and the version from list_watchlist. Does not grant download or upload permission.",false,ObjectSchema(Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("subject",StringSchema(min:1,max:2048))),"expected_version","subject")),
        new("list_watchlist","Read Bangumi tracking, download and upload permissions, seen episode counts, latest available episode and announced totals. Unknown episode numbers are not inferred from scheduled dates.",true,ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit")),
        new("set_watch_permission","Set one Bangumi watchlist permission using the expected_version from the latest list_watchlist snapshot. Enabling a permission requires the workflow to be stopped. Turning tracking off schedules permanent removal of verified, unprotected program-managed local media for that series. Only do this on an explicit user request to stop tracking.",false,ObjectSchema(Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("show_id",StringSchema(min:1,max:128)),("subject_id",IntegerSchema(0,int.MaxValue)),("permission",StringEnum("tracking","download","upload")),("enabled",BoolSchema())),"expected_version","show_id","subject_id","permission","enabled")),
        new("list_scope_pauses","Read preparation, upload and per-show pause states from the local control database.",true,ObjectSchema()),
        new("set_scope_pause","Pause or resume preparation, upload or one tracked show. This changes only local automation state and can be read back immediately.",false,ObjectSchema(Props(("scope",StringEnum("preparation","upload","show")),("key",StringSchema(max:128)),("paused",BoolSchema())),"scope","key","paused")),
        new("set_creator_pause","Pause or resume the signed-in creator automation profile. This is the same durable local hold used by the native recovery path.",false,ObjectSchema(Props(("paused",BoolSchema())),"paused")),
        new("list_render_tasks","Read up to 50 local rendering tasks with safe file-name and state fields.",true,ObjectSchema(Props(("limit",IntegerSchema(1,50))),"limit")),
        new("cancel_render_task","Cancel a queued or running local render task only if its generation and state still match the latest snapshot.",false,ObjectSchema(Props(("task_id",IntegerSchema(1,long.MaxValue)),("expected_generation",IntegerSchema(0,long.MaxValue)),("expected_state",StringEnum("queued","running"))),"task_id","expected_generation","expected_state")),
        new("retry_render_task","Retry a local render task in needs_review or cancelled state only if its generation and state still match the latest snapshot.",false,ObjectSchema(Props(("task_id",IntegerSchema(1,long.MaxValue)),("expected_generation",IntegerSchema(0,long.MaxValue)),("expected_state",StringEnum("needs_review","cancelled"))),"task_id","expected_generation","expected_state")),
        new("get_creator_account","Read the signed-in creator account summary, directory freshness and local receipt counts from the live desktop. No credentials are returned.",true,ObjectSchema(),"account"),
        new("list_creator_collections","Read a bounded page of collections from the current creator account directory, including collection states and local review counts. Directory freshness and expected_version are returned for guarded follow-up actions.",true,ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit"),"account"),
        new("inspect_creator_receipt","Read one tracked post via the current signed-in desktop. Reports owner, status, part and edit preflight checks only. Never uploads, edits, removes, logs in or returns credentials.",true,ObjectSchema(Props(("aid",IntegerSchema(1,9_007_199_254_740_991))),"aid"),"account"),
        new("inspect_creator_processing","Inspect one owned AID's processing and audit state. Page starts at 1, up to 20 parts. Pass a CID from this page for resolution progress. A read-only platform lookup cannot confirm a pending edit or publication.",true,
            ObjectSchema(Props(("aid",IntegerSchema(1,9_007_199_254_740_991)),("page",IntegerSchema(1,500)),("cid",IntegerSchema(1,9_007_199_254_740_991))),"aid"),"account",OpenWorld:true),
        new("list_creator_receipts","Read a bounded page of this account’s local submission receipts, optionally filtered by collection. Online membership and review status are marked unverified when the directory is incomplete or stale.",true,ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50)),("collection_id",IntegerSchema(0,9_007_199_254_740_991))),"offset","limit"),"account"),
        new("list_unbound_creator_seasons","Read the locally tracked Bangumi-linked shows that do not yet have a bound creator collection. Returns a candidate_version for a guarded creation request.",true,ObjectSchema(Props(("offset",IntegerSchema(0,int.MaxValue)),("limit",IntegerSchema(1,50))),"offset","limit")),
        new("manage_creator_season","Manage one creator collection through the native creator workflow. Requires a fresh list_creator_collections version; account-affecting actions retain the in-app confirmation and targeted readback.",false,ObjectSchema(Props(("action",StringEnum("add","dissolve","release")),("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("aid",IntegerSchema(0,9_007_199_254_740_991))),"action","expected_version","collection_id","aid"),"account",true,true),
        new("create_creator_season","Open the native creator preview for one locally tracked, Bangumi-linked show with no bound collection. Requires candidate_version from list_unbound_creator_seasons; the native preview and explicit in-app confirmation must complete before account writes, followed by targeted directory readback.",false,ObjectSchema(Props(("candidate_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),("show_id",StringSchema(min:1,max:128)),("subject_id",IntegerSchema(1,int.MaxValue))),"candidate_version","show_id","subject_id"),"account",true,false)
    ];
    static Dictionary<string,object> Props(params (string Name,object Schema)[] properties)=>properties.ToDictionary(x=>x.Name,x=>x.Schema,StringComparer.Ordinal);
    static object ObjectSchema(Dictionary<string,object>? properties=null,params string[] required){
        properties??=[];
        return required.Length==0?new{type="object",properties,additionalProperties=false}:new{type="object",properties,required,additionalProperties=false};
    }
    static object StringSchema(int? min=null,int? max=null,string? pattern=null){
        var schema=new Dictionary<string,object>{{"type","string"}};
        if(min.HasValue)schema["minLength"]=min.Value;if(max.HasValue)schema["maxLength"]=max.Value;if(pattern is not null)schema["pattern"]=pattern;return schema;
    }
    static object StringEnum(params string[] values)=>new{type="string",@enum=values};
    static object IntegerSchema(long min,long max)=>new{type="integer",minimum=min,maximum=max};
    static object BoolSchema()=>new{type="boolean"};
    static object PostingHoldSchema(bool resume){
        var fields=Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),
            ("collection_id",IntegerSchema(1,9_007_199_254_740_991)),("episode",IntegerSchema(resume?0:1,99999)),
            ("aid",IntegerSchema(0,9_007_199_254_740_991)));
        if(!resume)return ObjectSchema(fields,"expected_version","collection_id","episode","aid");
        fields["source_version"]=StringSchema(64,64,"^[A-Fa-f0-9]{64}$");
        fields["mode"]=StringEnum("normal","split");
        var overrideTail=ObjectSchema(Props(("part",IntegerSchema(1,10000)),("tail",StringEnum("none","quick","first","second")),
            ("tail_index",IntegerSchema(0,Xuji.Core.AutoTailSettings.MaxSegments))),"part","tail","tail_index");
        fields["split"]=ObjectSchema(Props(("target_seconds",IntegerSchema(1,7200)),("jitter_seconds",IntegerSchema(0,3599)),
            ("tail",StringEnum("none","quick","first","second")),("tail_index",IntegerSchema(0,Xuji.Core.AutoTailSettings.MaxSegments)),
            ("part_tails",ArraySchema(overrideTail,10000))),
            "target_seconds","jitter_seconds","tail","tail_index");
        fields["confirm"]=BoolSchema();
        return ObjectSchema(fields,"expected_version","collection_id","episode","aid","mode","confirm");
    }
    static object ArraySchema(object items,int maxItems)=>new{type="array",items,maxItems};
    static object LifecycleMutationSchema()=>ObjectSchema(Props(
        ("expected_instance_id",StringSchema(32,32,"^[0-9a-f]{32}$")),
        ("expected_revision",StringSchema(64,64,"^[0-9A-F]{64}$"))),"expected_instance_id","expected_revision");
    static object DesktopPreferencesSchema()=>new{
        type="object",additionalProperties=false,minProperties=2,required=new[]{"expected_version"},
        properties=Props(("expected_version",StringSchema(64,64,"^[A-Fa-f0-9]{64}$")),
            ("accent",IntegerSchema(0,4)),("spacing",IntegerSchema(0,2)),("opaque",BoolSchema()),("focus",BoolSchema()),
            ("startup_page",StringEnum("工作台","多源追番与自动下载","实际逐集进度","B站投稿与扫码登录","剪辑与投稿工具","运行记录","环境与路径","后台渲染")),
            ("pinned_pages",new{type="array",items=StringSchema(min:1,max:64),maxItems=6,uniqueItems=true}),
            ("show_status",BoolSchema()),("show_news",BoolSchema()),("show_shortcuts",BoolSchema()),("show_stats",BoolSchema()))
    };

    static string BuildQueueMutationCommand(string name,JsonElement call){
        string[] expected=name switch{
            "set_priority"=>new[]{"priority"},"move_queue_item"=>new[]{"item_key","neighbor_key","direction"},
            "park_queue_item" or "restore_queue_item"=>new[]{"item_key"},_=>[]
        };
        var args=MutationArguments(call,expected);
        string ReadString(string key){
            if(!args.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(value.GetString()))
                throw new McpCallException(key+" must be a non-empty string.");
            return value.GetString()!;
        }
        string ControlKey(string key){
            string value=ReadString(key);
            if(!CreatorQueueControlKey.IsValid(value))throw new McpCallException(key+" must be an opaque controlKey from the latest queue snapshot.");
            return value;
        }
        return name switch{
            "set_priority"=>PriorityCommand(ReadString("priority")),
            "move_queue_item"=>BuildMoveCommand(ControlKey("item_key"),ControlKey("neighbor_key"),ReadString("direction")),
            "park_queue_item"=>"queue-state:"+ControlKey("item_key")+":park",
            "restore_queue_item"=>"queue-state:"+ControlKey("item_key")+":restore",
            _=>throw new McpCallException("Unknown queue tool.")
        };
    }
    static string BuildWorkflowCommand(string name,JsonElement call){
        if(name is not ("start_full_workflow" or "stop_full_workflow"))throw new McpCallException("Unknown workflow tool.");
        if(call.TryGetProperty("arguments",out var args)&&(args.ValueKind!=JsonValueKind.Object||args.EnumerateObject().Any()))
            throw new McpCallException(name+" takes no arguments.");
        return name=="start_full_workflow"?"start-workflow":"stop-workflow";
    }
    static string BuildDesktopControlCommand(JsonElement call){
        if(!call.TryGetProperty("arguments",out var outer)||outer.ValueKind!=JsonValueKind.Object)
            throw new McpCallException("desktop_control requires an arguments object.");
        foreach(var property in outer.EnumerateObject())if(property.Name is not ("operation" or "arguments"))throw new McpCallException("Unsupported desktop_control argument.");
        if(!outer.TryGetProperty("operation",out var operation)||operation.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(operation.GetString()))
            throw new McpCallException("desktop_control.operation is required.");
        if(!outer.TryGetProperty("arguments",out var args)||args.ValueKind!=JsonValueKind.Object)
            throw new McpCallException("desktop_control.arguments must be an object.");
        string op=operation.GetString()!;
        if(!CreatorControlProtocol.IsKnownOperation(op))throw new McpCallException("Unknown desktop_control operation.");
        return CreatorControlProtocol.Encode(op,args);
    }
    static string BuildDesktopOperationCommand(string operation,JsonElement call){
        if(!CreatorControlProtocol.IsKnownOperation(operation))throw new McpCallException("Unknown desktop operation.");
        using var empty=JsonDocument.Parse("{}");
        var args=call.TryGetProperty("arguments",out var supplied)?supplied:empty.RootElement;
        if(args.ValueKind!=JsonValueKind.Object)throw new McpCallException(operation+" requires an arguments object.");
        return CreatorControlProtocol.Encode(operation,args);
    }
    static async Task<object> DesktopControlCallAsync(JsonElement call){
        string command=BuildDesktopControlCommand(call);
        if(CreatorControlProtocol.TryParse(command,out var request)&&request?.Operation is "manage_creator_season" or "create_creator_season")
            return StartTrackedOperation(request.Operation,command);
        return await QueueMutationAsync(command,includeSnapshot:true).ConfigureAwait(false);
    }
    static object StartTrackedOperation(string operation,string command){
        string dedupeKey=OperationDedupeKey(operation,command);
        string? taskId=OperationRegistry.Start(operation,dedupeKey,async()=>await QueueMutationAsync(command,includeSnapshot:true).ConfigureAwait(false));
        if(taskId is null)throw new McpCallException("MCP 操作记录已满；本次操作没有启动，请先读取已有任务状态。");
        return new{source="xuji_desktop_mcp",current=true,task_id=taskId,operation,state="running",
            message="操作已交给桌面工作台处理；请用 desktop_operation_status 查询。若结果不明，先核对桌面状态，不要直接重发。",
            resubmitSafe=false,observedAt=DateTimeOffset.UtcNow};
    }
    static string OperationDedupeKey(string operation,string command){
        string canonical=operation;
        if(CreatorControlProtocol.TryParse(command,out var request)&&request?.Operation==operation){
            string[] keys=operation=="create_creator_season"
                ?["candidate_version","show_id","subject_id"]
                :["action","expected_version","collection_id","aid"];
            foreach(string key in keys)
                canonical+="\n"+(request.Arguments.TryGetProperty(key,out var value)?value.GetRawText():"<missing>");
        }else canonical+="\n"+command;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
    static object ReadOperationStatus(JsonElement call){
        var args=MutationArguments(call,["task_id"]);
        if(!args.TryGetProperty("task_id",out var task)||task.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(task.GetString()))
            throw new McpCallException("task_id must be a non-empty string.");
        string id=task.GetString()!;
        if(id.Length!=32||!Guid.TryParseExact(id,"N",out _))throw new McpCallException("task_id 必须是操作启动时返回的 32 位 ID。");
        var status=OperationRegistry.Read(id);
        return new{source="mcp_process_memory",current=true,known=status.Known,task_id=status.TaskId,
            operation=status.Operation,state=status.State,started_at=status.StartedAt,updated_at=status.UpdatedAt,
            result=status.Result,error_type=status.ErrorType,needs_recheck=status.NeedsRecheck,
            resubmitSafe=false,observedAt=DateTimeOffset.UtcNow};
    }
    static object DesktopCapabilities()=>new{
        source="xuji_desktop_mcp",current=true,observedAt=DateTimeOffset.UtcNow,
        operations=NativeDesktopToolSpecs().Select(tool=>new{operation=tool.Name,scope=tool.Scope,changesAccount=tool.ChangesAccount}).ToArray(),
        workflowTools=new[]{
            new{name="workflow_status",readOnly=true,changesAccount=false,requiresNativeConfirmation=false},
            new{name="start_full_workflow",readOnly=false,changesAccount=true,requiresNativeConfirmation=false},
            new{name="stop_full_workflow",readOnly=false,changesAccount=false,requiresNativeConfirmation=false}
        },
        note="远端稿件删除、合集写入和公开投稿仍必须走应用内的显式确认与定点回读流程；本 MCP 不提供裸远端请求。"
    };
    static string PriorityCommand(string priority)=>priority is "normal" or "gaps" or "repairs"
        ?"set-priority:"+priority:throw new McpCallException("priority must be normal, gaps, or repairs.");
    static string BuildMoveCommand(string itemKey,string neighborKey,string direction){
        if(direction is not ("up" or "down"))throw new McpCallException("direction must be up or down.");
        if(itemKey==neighborKey)throw new McpCallException("item_key and neighbor_key must identify different items.");
        return "queue-move:"+itemKey+":"+neighborKey+":"+direction;
    }
    static JsonElement MutationArguments(JsonElement call,string[] expected){
        if(!call.TryGetProperty("arguments",out var args)||args.ValueKind!=JsonValueKind.Object)
            throw new McpCallException("Tool arguments must be an object.");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in args.EnumerateObject()){
            if(!expected.Contains(property.Name,StringComparer.Ordinal))throw new McpCallException("Unsupported argument.");
            if(!seen.Add(property.Name))throw new McpCallException("Duplicate arguments are not supported.");
        }
        if(seen.Count!=expected.Length||expected.Any(key=>!seen.Contains(key)))throw new McpCallException("Missing required argument.");
        return args;
    }
    static async Task<object> QueueMutationAsync(string command,bool includeSnapshot=false){
        // Local configuration edits such as automatic-tail media validation may
        // inspect several large files. The desktop pipe has the same extended
        // window; short queue mutations keep their original fast timeout.
        using var timeout=new CancellationTokenSource(command.StartsWith("desktop-control-v1:",StringComparison.Ordinal)
            ?TimeSpan.FromMinutes(10):TimeSpan.FromSeconds(8));
        string reply=await CreatorCommandClient.SendRaw(command,timeout.Token).ConfigureAwait(false);
        using var document=JsonDocument.Parse(reply,new JsonDocumentOptions{MaxDepth=32});
        var root=document.RootElement;
        object? snapshot=null;
        if(includeSnapshot&&root.TryGetProperty("snapshot",out var captured)&&captured.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            snapshot=captured.Clone();
        DesktopShutdownObservation? processObservation=null;
        if(Bool(root,"ok")&&Text(root,"state")=="accepted"&&
            CreatorControlProtocol.TryParse(command,out var operation)&&operation?.Operation=="shutdown_desktop"&&
            root.TryGetProperty("identity",out var identityNode)){
            var identity=identityNode.Deserialize<CreatorProcessIdentity>(Json);
            if(identity is not null)processObservation=await MainWindow.ObserveDesktopShutdownAsync(identity,timeout.Token).ConfigureAwait(false);
        }
        // A live listener can return a stale cached observation. Preserve the
        // desktop's freshness flag in both direct and desktop_control replies.
        bool current=snapshot is not JsonElement {ValueKind:JsonValueKind.Object} payload||
            !payload.TryGetProperty("current",out var freshness)||freshness.ValueKind!=JsonValueKind.False;
        return new{source="live_desktop_memory",current,accepted=Bool(root,"ok"),state=Sanitize(Text(root,"state")),
            message=Sanitize(Text(root,"message")),snapshot,identity=ProcessIdentity(root),processObservation,
            completed=processObservation?.Completed,workflow=WorkflowRuntime(root),observedAt=DateTimeOffset.UtcNow};
    }

    static string? ReadLine(StreamReader reader){
        var b=new StringBuilder(256);
        while(true){
            int c=reader.Read();
            if(c<0)return b.Length==0?null:b.ToString();
            if(c=='\n')return b.ToString().TrimEnd('\r');
            if(b.Length<=MaxLine)b.Append((char)c);
        }
    }
    static void Write(StreamWriter output,object message)=>output.WriteLine(JsonSerializer.Serialize(message,Json));
    static object ServerInfo()=>new{name="xuji-desktop-control",version=CreatorProcessIdentity.Current.AppVersion};
    static object Success(JsonElement? id,object result,bool modern=false){
        JsonNode payload=JsonSerializer.SerializeToNode(result,Json)!;
        if(modern&&payload is JsonObject obj){
            obj["resultType"]??="complete";
            obj["ttlMs"]??=0;
            obj["cacheScope"]??="private";
            obj["_meta"]=new JsonObject{
                ["io.modelcontextprotocol/serverInfo"]=JsonSerializer.SerializeToNode(ServerInfo(),Json),
                ["io.modelcontextprotocol/protocolVersion"]=Version};
        }
        return new{jsonrpc="2.0",id,result=payload};
    }
    static object Error(JsonElement? id,int code,string message,object? data=null)=>new{jsonrpc="2.0",id,error=new{code,message,data}};
    static bool TryModernMeta(JsonElement root,out string? version){
        version=null;
        if(!root.TryGetProperty("params",out var p)||p.ValueKind!=JsonValueKind.Object||!p.TryGetProperty("_meta",out var m)||m.ValueKind!=JsonValueKind.Object)return false;
        if(!m.TryGetProperty("io.modelcontextprotocol/protocolVersion",out var v)||v.ValueKind!=JsonValueKind.String)return false;
        version=v.GetString();
        return m.TryGetProperty("io.modelcontextprotocol/clientInfo",out var info)&&info.ValueKind==JsonValueKind.Object&&
            m.TryGetProperty("io.modelcontextprotocol/clientCapabilities",out var caps)&&caps.ValueKind==JsonValueKind.Object;
    }
    static EventArgs Arguments(JsonElement call){
        if(!call.TryGetProperty("arguments",out var a))return new(0,30);
        if(a.ValueKind!=JsonValueKind.Object)throw new McpCallException("Tool arguments must be an object.");
        foreach(var x in a.EnumerateObject())if(x.Name is not ("after_id" or "limit"))throw new McpCallException("Unsupported argument.");
        long after=0;int limit=30;
        if(a.TryGetProperty("after_id",out var n)&&(!n.TryGetInt64(out after)||after<0))throw new McpCallException("after_id must be a non-negative integer.");
        if(a.TryGetProperty("limit",out var l)&&(!l.TryGetInt32(out limit)||limit is <1 or >50))throw new McpCallException("limit must be between 1 and 50.");
        return new(after,limit);
    }
    static QueueArgs QueueArguments(JsonElement call){
        if(!call.TryGetProperty("arguments",out var a))return new(0,20,0,20);
        if(a.ValueKind!=JsonValueKind.Object)throw new McpCallException("Tool arguments must be an object.");
        foreach(var x in a.EnumerateObject())if(x.Name is not ("item_offset" or "item_limit" or "group_offset" or "group_limit"))throw new McpCallException("Unsupported argument.");
        int itemOffset=0,itemLimit=20,groupOffset=0,groupLimit=20;
        if(a.TryGetProperty("item_offset",out var io)&&(!io.TryGetInt32(out itemOffset)||itemOffset<0))throw new McpCallException("item_offset must be a non-negative integer.");
        if(a.TryGetProperty("item_limit",out var il)&&(!il.TryGetInt32(out itemLimit)||itemLimit is <1 or >20))throw new McpCallException("item_limit must be between 1 and 20.");
        if(a.TryGetProperty("group_offset",out var go)&&(!go.TryGetInt32(out groupOffset)||groupOffset<0))throw new McpCallException("group_offset must be a non-negative integer.");
        if(a.TryGetProperty("group_limit",out var gl)&&(!gl.TryGetInt32(out groupLimit)||groupLimit is <1 or >20))throw new McpCallException("group_limit must be between 1 and 20.");
        return new(itemOffset,itemLimit,groupOffset,groupLimit);
    }
    sealed record EventArgs(long AfterId,int Limit);
    sealed record QueueArgs(int ItemOffset,int ItemLimit,int GroupOffset,int GroupLimit);
    sealed class McpCallException(string message):Exception(message);
    static void ValidateNoArguments(JsonElement call){
        if(!call.TryGetProperty("arguments",out var a))return;
        if(a.ValueKind!=JsonValueKind.Object||a.EnumerateObject().Any())throw new McpCallException("workflow_status takes no arguments.");
    }
    static async Task<object> StatusAsync(){
        object live;
        try{
            Console.Error.WriteLine("status: sending live pipe request");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var pending=CreatorCommandClient.Send("status",timeout.Token);
            if(await Task.WhenAny(pending,Task.Delay(TimeSpan.FromMilliseconds(4500))).ConfigureAwait(false)!=pending){
                timeout.Cancel();throw new TimeoutException("Live status request timed out.");
            }
            Console.Error.WriteLine("status: pipe task completed");
            string reply=await pending.ConfigureAwait(false);
            using var doc=JsonDocument.Parse(reply);
            var root=doc.RootElement;
            live=new{
                source="live_desktop_pipe",available=root.TryGetProperty("ok",out var ok)&&ok.GetBoolean(),
                state=Text(root,"state"),message=Sanitize(Text(root,"message")),loggedIn=Bool(root,"loggedIn"),
                armed=Bool(root,"armed"),busy=Bool(root,"busy"),ready=Bool(root,"ready"),
                currentEpisode=Int(root,"episode"),receiptCount=StatusReceiptCount(root),receiptSource="local_posts",
                identity=ProcessIdentity(root),workflow=WorkflowRuntime(root),
                observedAt=DateTimeOffset.UtcNow
            };
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or InvalidDataException or OperationCanceledException){
            Console.Error.WriteLine("status: live pipe unavailable");
            live=new{source="live_desktop_pipe",available=false,error="Live desktop process unavailable: "+ex.GetType().Name};
        }
        Console.Error.WriteLine("status: reading persisted snapshot");
        return new{monitor=CreatorProcessIdentity.Current,live,persisted=ReadControlSnapshot()};
    }
    // The v1 desktop pipe always carries a nonnegative integer. Only the
    // monitor's projection distinguishes a missing observation from true zero.
    internal static int? StatusReceiptCount(JsonElement root){
        if(!Bool(root,"loggedIn"))return null;
        if(root.TryGetProperty("workflow",out var workflow)&&workflow.ValueKind==JsonValueKind.Object&&
            workflow.TryGetProperty("stages",out var stages)&&stages.ValueKind==JsonValueKind.Array){
            foreach(var item in stages.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object||Text(item,"stage")!="receipt")continue;
                if(Text(item,"state") is "signedOut" or "loading" or "unavailable")return null;
            }
        }
        return NullableInt(root,"receipts");
    }
    static object? ProcessIdentity(JsonElement root){
        if(!root.TryGetProperty("identity",out var identity)||identity.ValueKind!=JsonValueKind.Object)return null;
        return new{appVersion=Sanitize(Text(identity,"appVersion")),buildKind=Sanitize(Text(identity,"buildKind")),
            processId=Int(identity,"processId"),instanceId=Sanitize(Text(identity,"instanceId")),
            startedAt=NullableDate(identity,"startedAt"),pipeProtocolVersion=Sanitize(Text(identity,"pipeProtocolVersion"))};
    }
    static async Task<object> QueueSnapshotAsync(QueueArgs args){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string command=string.Create(CultureInfo.InvariantCulture,
            $"queue-snapshot:{args.ItemOffset}:{args.ItemLimit}:{args.GroupOffset}:{args.GroupLimit}");
        string reply=await CreatorCommandClient.SendRaw(command,timeout.Token).ConfigureAwait(false);
        using var document=JsonDocument.Parse(reply,new JsonDocumentOptions{MaxDepth=32});
        var root=document.RootElement;
        if(!Bool(root,"ok"))return new{source="live_desktop_memory",current=true,available=false,
            state=Sanitize(Text(root,"state")),reason=Sanitize(Text(root,"message")),observedAt=DateTimeOffset.UtcNow};
        if(!root.TryGetProperty("snapshot",out var snapshot)||snapshot.ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException("Desktop queue snapshot is missing.");
        var items=snapshot.TryGetProperty("items",out var rows)&&rows.ValueKind==JsonValueKind.Array
            ?rows.EnumerateArray().Select(QueueItem).ToArray():[];
        var groups=snapshot.TryGetProperty("groups",out var groupRows)&&groupRows.ValueKind==JsonValueKind.Array
            ?groupRows.EnumerateArray().Select(QueueGroup).ToArray():[];
        int total=Int(snapshot,"totalCount"),groupCount=Int(snapshot,"groupCount");
        int itemOffset=Int(snapshot,"itemOffset"),itemLimit=Int(snapshot,"itemPageSize");
        int groupOffset=Int(snapshot,"groupOffset"),groupLimit=Int(snapshot,"groupPageSize");
        int? itemNext=Bool(snapshot,"itemsHaveMore")?itemOffset+itemLimit:null;
        int? groupNext=Bool(snapshot,"groupsHaveMore")?groupOffset+groupLimit:null;
        var itemPage=new{offset=itemOffset,limit=itemLimit,total,nextOffset=itemNext,hasMore=Bool(snapshot,"itemsHaveMore")};
        var groupPage=new{offset=groupOffset,limit=groupLimit,total=groupCount,nextOffset=groupNext,hasMore=Bool(snapshot,"groupsHaveMore")};
        return new{source="live_desktop_memory",current=true,available=Bool(snapshot,"available"),
            capturedAt=Date(snapshot,"capturedAt"),directoryCapturedAt=NullableDate(snapshot,"directoryCapturedAt"),
            accountSynchronized=Bool(snapshot,"accountSynchronized"),isRanking=Bool(snapshot,"isRanking"),
            rankingFailed=Bool(snapshot,"rankingFailed"),state=Sanitize(Text(snapshot,"state")),
            priorityMode=Sanitize(Text(snapshot,"priorityMode")),priorityLabel=Sanitize(Text(snapshot,"priorityLabel")),
            episodeOrder=Sanitize(Text(snapshot,"episodeOrder")),currentKind=Sanitize(Text(snapshot,"currentKind")),
            currentEpisode=NullableInt(snapshot,"currentEpisode"),currentCollection=Sanitize(Text(snapshot,"currentCollection")),
            currentReason=Sanitize(Text(snapshot,"currentReason")),totalCount=Int(snapshot,"totalCount"),
            executableCount=Int(snapshot,"executableCount"),removedCount=Int(snapshot,"removedCount"),
            waitingDownloadCount=Int(snapshot,"waitingDownloadCount"),waitingRenderCount=Int(snapshot,"waitingRenderCount"),
            heldCount=Int(snapshot,"heldCount"),needsReviewCount=Int(snapshot,"needsReviewCount"),
            metadataWaitCount=Int(snapshot,"metadataWaitCount"),localFileCount=Int(snapshot,"localFileCount"),
            occupiedCount=Int(snapshot,"occupiedCount"),nativeHeldCount=Int(snapshot,"nativeHeldCount"),groupCount,
            itemPage,groupPage,page=itemPage,groups,items,workflow=WorkflowRuntime(root),observedAt=DateTimeOffset.UtcNow};
    }
    // Explicit projection rather than forwarding arbitrary pipe content. Older desktops
    // return null, which must not be interpreted as an open gate or idle pipeline.
    static object? WorkflowRuntime(JsonElement root){
        if(!root.TryGetProperty("workflow",out var workflow)||workflow.ValueKind!=JsonValueKind.Object||
            !workflow.TryGetProperty("gate",out var gate)||gate.ValueKind!=JsonValueKind.Object)return null;
        var stages=workflow.TryGetProperty("stages",out var entries)&&entries.ValueKind==JsonValueKind.Array
            ?entries.EnumerateArray().Take(8).Select(x=>(object)new{
                stage=Sanitize(Text(x,"stage")),state=Sanitize(Text(x,"state")),enabled=Bool(x,"enabled"),
                active=x.TryGetProperty("active",out var active)&&active.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ?(bool?)active.GetBoolean():null,
                message=Sanitize(Text(x,"message")),observedAt=NullableDate(x,"observedAt"),
                nextCheckAt=NullableDate(x,"nextCheckAt")
            }).ToArray():[];
        object? lastIssue=null;
        if(workflow.TryGetProperty("lastIssue",out var fault)&&fault.ValueKind==JsonValueKind.Object)
            lastIssue=new{at=NullableDate(fault,"at"),stage=Sanitize(Text(fault,"stage")),subject=Int(fault,"subject"),
                episode=Int(fault,"episode"),code=Sanitize(Text(fault,"code")),reason=Sanitize(Text(fault,"reason")),deferred=Bool(fault,"deferred")};
        object? startRequest=null;
        if(workflow.TryGetProperty("startRequest",out var start)&&start.ValueKind==JsonValueKind.Object&&
            start.TryGetProperty("requested",out var requested)&&requested.ValueKind is JsonValueKind.True or JsonValueKind.False&&
            start.TryGetProperty("state",out var startState)&&startState.ValueKind==JsonValueKind.String&&
            start.TryGetProperty("reason",out var startReason)&&startReason.ValueKind==JsonValueKind.String)
            startRequest=new{requested=requested.GetBoolean(),state=Sanitize(startState.GetString()!),reason=Sanitize(startReason.GetString()!)};
        return new{source="live_desktop_memory",current=true,capturedAt=NullableDate(workflow,"capturedAt"),lastIssue,startRequest,
            gate=new{state=Sanitize(Text(gate,"state")),submissionBlocked=Bool(gate,"submissionBlocked"),
                armed=Bool(gate,"armed"),loggedIn=Bool(gate,"loggedIn"),globalPaused=Bool(gate,"globalPaused"),
                reason=Sanitize(Text(gate,"reason")),quotaUntil=NullableDate(gate,"quotaUntil"),
                frequencyUntil=NullableDate(gate,"frequencyUntil"),nextCheckAt=NullableDate(gate,"nextCheckAt")},stages};
    }
    static object QueueGroup(JsonElement x)=>new{collection=Sanitize(Text(x,"collection")),show=Sanitize(Text(x,"show")),
        totalCount=Int(x,"totalCount"),executableCount=Int(x,"executableCount"),removedCount=Int(x,"removedCount"),
        waitingDownloadCount=Int(x,"waitingDownloadCount"),waitingRenderCount=Int(x,"waitingRenderCount"),
        heldCount=Int(x,"heldCount"),needsReviewCount=Int(x,"needsReviewCount"),metadataWaitCount=Int(x,"metadataWaitCount")};
    static object QueueItem(JsonElement x)=>new{index=Int(x,"index"),show=Sanitize(Text(x,"show")),episode=Int(x,"episode"),
        collection=Sanitize(Text(x,"collection")),title=Sanitize(Text(x,"title")),state=Sanitize(Text(x,"state")),stage=Sanitize(Text(x,"stage")),
        executionSequence=NullableInt(x,"executionSequence"),removedSequence=NullableInt(x,"removedSequence"),
        priorityReason=Sanitize(Text(x,"priorityReason")),blockingReason=Sanitize(Text(x,"blockingReason")),
        sourceFileName=SanitizeLeaf(Text(x,"sourceFileName")),outputFileName=SanitizeLeaf(Text(x,"outputFileName")),
        renderState=Sanitize(Text(x,"renderState")),uploadState=Sanitize(Text(x,"uploadState")),
        enabled=Bool(x,"enabled"),hasReceipt=Bool(x,"hasReceipt"),review=Bool(x,"review"),active=Bool(x,"active"),
        controlKey=QueueControlKey(x)};
    static string? QueueControlKey(JsonElement x){
        if(Bool(x,"active")||Text(x,"state") is not (CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked))return null;
        string key=Text(x,"controlKey");
        return CreatorQueueControlKey.IsValid(key)?key:null;
    }
    static string SanitizeLeaf(string value){
        if(string.IsNullOrWhiteSpace(value))return "";
        return Sanitize(Path.GetFileName(value));
    }
    static DateTimeOffset? NullableDate(JsonElement x,string name)=>
        x.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String&&value.TryGetDateTimeOffset(out var date)?date:null;
    static DateTimeOffset? Date(JsonElement x,string name)=>NullableDate(x,name);
    // Nullable numeric fields are emitted as JSON null for items that have not
    // entered execution yet.  TryGetInt32 throws InvalidOperationException on
    // a present-but-null JsonElement, so check the token kind before reading it.
    static int? NullableInt(JsonElement x,string name)=>x.TryGetProperty(name,out var value)&&
        value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var n)?n:null;
    static object ReadControlSnapshot(){
        string path=RuntimePaths.Database;
        if(!File.Exists(path))return new{source="persisted_database",available=false,current=false,error="Database unavailable."};
        try{
            using var db=OpenReadonly(path);
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT intent,generation FROM control WHERE id=1";
            string intent;long generation;
            using(var r=cmd.ExecuteReader()){
                if(!r.Read())return new{source="persisted_database",available=false,current=false,error="Control row unavailable."};
                intent=r.GetString(0);generation=r.GetInt64(1);
            }
            using var last=db.CreateCommand();last.CommandText="SELECT id,at,kind FROM events ORDER BY id DESC LIMIT 1";
            using var e=last.ExecuteReader();
            long lastId=0;string? at=null;string? kind=null;
            if(e.Read()){lastId=e.GetInt64(0);at=e.GetString(1);kind=e.GetString(2);}
            DateTimeOffset? lastEventAt=DateTimeOffset.TryParse(at,out var parsed)?parsed:null;
            return new{source="persisted_database",available=true,current=false,intent,generation,lastEventId=lastId,lastEventAt, lastEventKind=kind,
                ageSeconds=lastEventAt is {} time?Math.Max(0,(long)(DateTimeOffset.UtcNow-time).TotalSeconds):(long?)null,
                note="Durable snapshot only; it does not establish the desktop's current in-memory workflow state."};
        }catch(Exception ex){
            return new{source="persisted_database",available=false,current=false,error="Snapshot unavailable: "+ex.GetType().Name};
        }
    }
    static object ReadEvents(EventArgs args){
        string path=RuntimePaths.Database;
        if(!File.Exists(path))throw new McpCallException("Event store unavailable; no event database exists.");
        using var db=OpenReadonly(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText=args.AfterId==0
            ?"SELECT id,at,kind,detail FROM events ORDER BY id DESC LIMIT $limit"
            :"SELECT id,at,kind,detail FROM events WHERE id>$after ORDER BY id ASC LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit",args.Limit);
        if(args.AfterId!=0)cmd.Parameters.AddWithValue("$after",args.AfterId);
        var rows=new List<(long Id,string At,string Kind,string Detail)>(args.Limit);
        using(var r=cmd.ExecuteReader())while(r.Read())rows.Add((r.GetInt64(0),r.GetString(1),r.GetString(2),Sanitize(r.GetString(3))));
        if(args.AfterId==0)rows.Reverse();
        long next=rows.Count==0?args.AfterId:rows[^1].Id;
        return new{source="persisted_event_log",current=false,events=rows.Select(x=>new{id=x.Id,at=x.At,kind=x.Kind,detail=x.Detail}),next_after_id=next};
    }
    static SqliteConnection OpenReadonly(string path){
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=1,Cache=SqliteCacheMode.Private}.ToString());
        try{db.Open();using var pragma=db.CreateCommand();pragma.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";pragma.ExecuteNonQuery();return db;}
        catch{db.Dispose();throw;}
    }
    static string Sanitize(string value){
        // Do not attempt to parse partially logged credentials: omit the entire
        // message when a credential marker is present, including cookie lists.
        if(Regex.IsMatch(value,@"(?i)authorization|bearer\s|cookie|sessdata|bili_jct|access[_-]?token|refresh[_-]?token|access[_-]?key|password|secret|csrf|\btoken\s*[:=]"))
            return "[敏感详情已隐藏]";
        var text=AbsolutePath.Replace(value,"[本机路径]");
        text=AccountId.Replace(text,"[账号编号]");
        text=VideoId.Replace(text,"[稿件编号]");
        text=CredentialPattern.Replace(text,"[凭证已隐藏]");
        text=SensitiveQuery.Replace(text,"$1[已隐藏]");
        return text.Length<=180?text:text[..180]+"…";
    }
    static string Text(JsonElement x,string name)=>x.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
    static bool Bool(JsonElement x,string name)=>x.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
    static int Int(JsonElement x,string name)=>x.TryGetProperty(name,out var v)&&
        v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out var n)?n:0;
}
