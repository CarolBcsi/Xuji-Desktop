# Xuji local MCP monitor

The desktop executable accepts the --mcp argument as a separate stdio MCP host. It does not start a second desktop worker. The workflow_status tool reads the current-user desktop pipe and includes a distinct persisted database snapshot marked current=false; when the live pipe cannot answer, the tool reports it as unavailable instead of treating old database state as current. The recent_events tool reads at most 50 durable event rows from SQLite in read-only/query-only mode. Event details are clipped and redact local paths, account IDs, video IDs, and common credential/query patterns.

The server is read-only. It exposes `workflow_status`, `recent_events`, and `queue_snapshot`; the last tool reads the current desktop-memory queue in independently paged item and collection pages (maximum 20 rows each), including the full counts and stage/blocker summaries. It does not expose prepare, upload, cancel, delete, login, or queue mutation methods. A queue-snapshot result marked unavailable is not a successful queue read; in particular, an older desktop pipe does not support this command. The --mcp mode supports MCP revision 2026-07-28 (server/discover and per-request _meta) and the legacy initialize handshake for revisions 2025-11-25, 2025-03-26, and 2024-11-05.

New desktops also include a `workflow` observation in live status and queue replies. It reports the current submission gate (including separate quota and frequency deadlines) and six separate stages: source watch, download, render, upload, receipt and collection membership. These observations remain available through status before the account queue finishes synchronizing. `enabled` describes a scheduler; `active: null` means instantaneous work is not observed. A download state of `checkingOrReceiving` identifies the running source/download routine and does not assert byte transfer. A gate of `open` only means no captured submission restriction; normal scope, media and permission checks still apply. An older desktop yields `workflow: null`, never invented idle stages or an open gate.

To register a built executable with Codex, add a stdio server entry to the user's config.toml and point it at the newly built executable. Replace the example path with the exact release path; do not point it at a currently running or older build:

    [mcp_servers.xuji_monitor]
    command = 'E:\Snow Output\序集桌面版\artifacts\Creator-0.55.55\Xuji.Desktop.exe'
    args = ['--mcp']
    startup_timeout_sec = 10
    tool_timeout_sec = 8

Restart Codex after saving the configuration. Available tools are `workflow_status`, `recent_events`, and `queue_snapshot`. A durable snapshot is historical evidence only; current=false is intentional. The live queue snapshot requires a desktop version that implements its paging command.
