param([string]$Executable="",[switch]$ExpectUnavailablePipe)
$ErrorActionPreference='Stop'
if([string]::IsNullOrWhiteSpace($Executable)){
    $artifactRoot=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\artifacts')).Path
    $desktopSource=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\src\Xuji.Desktop')).Path
    $sourceStamp=(Get-ChildItem -LiteralPath $desktopSource -Filter '*.cs' -File -Recurse |
        Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
    $candidate=Get-ChildItem -LiteralPath $artifactRoot -Directory -Filter 'Creator-*' |
        Where-Object {Test-Path -LiteralPath (Join-Path $_.FullName 'Xuji.Desktop.exe')} |
        Where-Object {(Get-Item -LiteralPath (Join-Path $_.FullName 'Xuji.Desktop.exe')).LastWriteTimeUtc -ge $sourceStamp} |
        Sort-Object @{Expression={try{[version]$_.Name.Substring(8)}catch{[version]'0.0'}};Descending=$true} |
        Select-Object -First 1
    if(!$candidate){throw 'No Creator-* package is at least as new as the current desktop source. Build an isolated package or pass -Executable explicitly.'}
    $Executable=Join-Path $candidate.FullName 'Xuji.Desktop.exe'
}
$resolvedExecutable=(Resolve-Path -LiteralPath $Executable).Path
$expectedAppVersion=([Diagnostics.FileVersionInfo]::GetVersionInfo($resolvedExecutable).ProductVersion -split '\+',2)[0]
if([string]::IsNullOrWhiteSpace($expectedAppVersion)){throw 'Launched executable has no product version to validate.'}
$modernProtocol='2026-07-28'
$start=[Diagnostics.ProcessStartInfo]::new($resolvedExecutable)
$start.ArgumentList.Add('--mcp')
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$proc=[Diagnostics.Process]::Start($start)
$stderr=$proc.StandardError.ReadToEndAsync()
$count=0
function Request($request){
    $proc.StandardInput.WriteLine(($request|ConvertTo-Json -Depth 20 -Compress))
    $pending=$proc.StandardOutput.ReadLineAsync()
    if(!$pending.Wait(8000)){throw 'MCP response timed out'}
    $line=$pending.Result
    if(!$line){throw 'MCP closed stdout unexpectedly'}
    return $line|ConvertFrom-Json
}
function Check($condition,$label){
    if(!$condition){throw "FAIL $label"}
    $script:count++
    "PASS $label"
}
function ValidIdentity($identity){
    $startedAt=[DateTimeOffset]::MinValue
    return $null -ne $identity -and
        -not [string]::IsNullOrWhiteSpace([string]$identity.appVersion) -and
        -not [string]::IsNullOrWhiteSpace([string]$identity.buildKind) -and
        ($identity.processId -is [int] -or $identity.processId -is [long]) -and $identity.processId -gt 0 -and
        -not [string]::IsNullOrWhiteSpace([string]$identity.instanceId) -and
        [DateTimeOffset]::TryParse([string]$identity.startedAt,[ref]$startedAt) -and
        $identity.pipeProtocolVersion -ceq 'creator-pipe-v1'
}
function SameNames($actual,$expected){
    $actualNames=@($actual | Sort-Object)
    $expectedNames=@($expected | Sort-Object)
    return $actualNames.Count -eq $expectedNames.Count -and ($actualNames -join "`n") -ceq ($expectedNames -join "`n")
}
try{
    $r=Request @{jsonrpc='2.0';id=1;method='initialize';params=@{protocolVersion='unsupported'}}
    Check ($null -ne $r.error) 'unsupported initialize rejected'
    $r=Request @{jsonrpc='2.0';id=2;method='tools/list'}
    Check ($null -ne $r.error) 'failed initialize cannot unlock tools'
    $r=Request @{jsonrpc='2.0';id=3;method='initialize';params=@{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='xuji-smoke';version='1'}}}
    Check ($r.result.protocolVersion -eq '2025-11-25') 'legacy handshake'
    $legacyServerInfo=$r.result.serverInfo
    Check ($legacyServerInfo.name -ceq 'xuji-desktop-control' -and $legacyServerInfo.version -ceq $expectedAppVersion) 'legacy handshake reports the launched app version'
    $proc.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $r=Request @{jsonrpc='2.0';id=21;method='server/discover'}
    Check ($null -eq $r.error -and @($r.result.supportedVersions).Count -gt 0 -and
        $modernProtocol -cin @($r.result.supportedVersions)) 'modern protocol discovery'
    $modernServerInfo=$r.result._meta.'io.modelcontextprotocol/serverInfo'
    Check ($modernServerInfo.name -ceq $legacyServerInfo.name -and $modernServerInfo.version -ceq $expectedAppVersion) 'modern discovery reports the launched app version'
    Check ($r.result._meta.'io.modelcontextprotocol/protocolVersion' -ceq $modernProtocol) 'modern discovery response identifies the protocol'
    $modernMeta=@{'io.modelcontextprotocol/protocolVersion'=$modernProtocol;
        'io.modelcontextprotocol/clientInfo'=@{name='xuji-smoke';version='1'};
        'io.modelcontextprotocol/clientCapabilities'=@{}}
    $unsupportedMeta=$modernMeta.Clone()
    $unsupportedMeta['io.modelcontextprotocol/protocolVersion']='unsupported'
    $r=Request @{jsonrpc='2.0';id=22;method='tools/list';params=@{_meta=$unsupportedMeta}}
    Check ($r.error.code -eq -32022) 'unsupported modern protocol rejected'
    $r=Request @{jsonrpc='2.0';id=23;method='tools/list';params=@{_meta=$modernMeta}}
    $modernNames=@($r.result.tools | ForEach-Object {$_.name} | Sort-Object)
    $modernServerInfo=$r.result._meta.'io.modelcontextprotocol/serverInfo'
    Check ($null -eq $r.error -and $r.result.resultType -ceq 'complete' -and
        $modernServerInfo.name -ceq $legacyServerInfo.name -and $modernServerInfo.version -ceq $expectedAppVersion -and
        $r.result._meta.'io.modelcontextprotocol/protocolVersion' -ceq $modernProtocol -and
        $modernNames.Count -gt 0) 'modern protocol request preserves server identity'
    $r=Request @{jsonrpc='2.0';id=4;method='tools/list'}
    $tools=@($r.result.tools)
    $toolNames=@($tools | ForEach-Object {$_.name} | Sort-Object)
    $requiredToolNames=@('move_queue_item','park_queue_item','queue_snapshot','recent_events','restore_queue_item','set_priority','workflow_status','start_full_workflow','stop_full_workflow',
        'get_creator_account','list_creator_collections','list_creator_receipts','list_membership_audit','list_edit_receipts','inspect_creator_receipt','inspect_creator_processing','list_unbound_creator_seasons','manage_creator_season','create_creator_season','desktop_operation_status' | Sort-Object)
    Check ($r.id -eq 4 -and @($requiredToolNames | Where-Object {$_ -notin $toolNames}).Count -eq 0 -and
        @($toolNames | Group-Object | Where-Object Count -gt 1).Count -eq 0) 'notification silence and required monitor/queue tool discovery'
    Check (($toolNames -join "`n") -ceq ($modernNames -join "`n")) 'modern and legacy protocols discover the same tools'
    $creatorTools=@($tools | Where-Object {$_.name -in @('get_creator_account','list_creator_collections','list_creator_receipts','list_membership_audit','list_edit_receipts','inspect_creator_receipt','inspect_creator_processing','list_unbound_creator_seasons','manage_creator_season','create_creator_season')})
    $seasonTool=$creatorTools | Where-Object {$_.name -eq 'manage_creator_season'}
    Check ($creatorTools.Count -eq 10 -and ($creatorTools | Where-Object {$_.inputSchema.additionalProperties -ne $false}).Count -eq 0 -and
        ($creatorTools | Where-Object {$_.name -in @('get_creator_account','list_creator_collections','list_creator_receipts','list_membership_audit','list_edit_receipts','inspect_creator_receipt','inspect_creator_processing','list_unbound_creator_seasons') -and $_.annotations.readOnlyHint -ne $true}).Count -eq 0 -and
        $seasonTool.annotations.readOnlyHint -eq $false -and $seasonTool.annotations.destructiveHint -eq $true -and
        @($seasonTool.inputSchema.properties.action.enum).Count -eq 3) 'creator account/collection/receipt reads and guarded collection operation expose strict schemas and accurate annotations'
    $desktopEnvelope=$tools | Where-Object {$_.name -eq 'desktop_control'}
    $expectedNativeNames=@('use_all_adapted_sources','list_source_lines','list_replacement_cleanup','set_replacement_cleanup','list_sources','refresh_animeflow_sources','set_source_network','set_download_parallelism','refresh_animeko_sources','inspect_animeko_catalog','review_source_hold','set_source_download','set_source_enabled','move_source','pin_source','list_blocked_lines','replace_blocked_lines',
        'get_render_preferences','set_render_preferences','get_auto_tail_recipes','set_auto_tail_recipes','list_watchlist','track_bangumi_subject','set_watch_permission',
        'list_scope_pauses','set_scope_pause','set_creator_pause',
        'list_render_tasks','cancel_render_task','retry_render_task','get_creator_account','list_creator_collections','list_creator_receipts','inspect_creator_receipt','inspect_creator_processing',
        'list_unbound_creator_seasons','manage_creator_season','create_creator_season',
        'get_media_paths','set_media_paths','list_creator_collection_members','list_membership_audit','list_edit_receipts',
        'get_upload_priority_targets','set_upload_priority_target',
        'list_posting_holds','check_posting_source','resume_posting_hold','request_mosaic_redo',
        'list_desktop_pages','navigate_desktop_page','get_desktop_preferences','set_desktop_preferences',
        'get_desktop_info','stop_all_work','shutdown_desktop')
    $declaredNativeNames=@($desktopEnvelope.inputSchema.properties.operation.enum)
    $directNativeNames=@($toolNames | Where-Object {$_ -cin $expectedNativeNames})
    Check ($declaredNativeNames.Count -eq $expectedNativeNames.Count -and (SameNames $declaredNativeNames $expectedNativeNames) -and
        (SameNames $directNativeNames $expectedNativeNames)) 'direct creator operations match the exact native-control allowlist'
    $priorityRead=$tools | Where-Object name -CEQ 'get_upload_priority_targets'
    $priorityWrite=$tools | Where-Object name -CEQ 'set_upload_priority_target'
    Check ($priorityRead.annotations.readOnlyHint -eq $true -and $priorityRead.annotations.openWorldHint -eq $false -and
        $priorityRead.inputSchema.additionalProperties -eq $false -and @($priorityRead.inputSchema.properties.PSObject.Properties).Count -eq 0 -and
        $priorityWrite.annotations.readOnlyHint -eq $false -and $priorityWrite.annotations.openWorldHint -eq $false -and
        $priorityWrite.annotations.destructiveHint -eq $false -and $priorityWrite.inputSchema.additionalProperties -eq $false -and
        (SameNames @($priorityWrite.inputSchema.properties.PSObject.Properties.Name) @('collection','episode','clear')) -and
        (SameNames @($priorityWrite.inputSchema.required) @('collection','episode','clear')) -and
        $priorityWrite.inputSchema.properties.collection.type -ceq 'string' -and
        $priorityWrite.inputSchema.properties.collection.pattern -ceq '^(?:[1-9][0-9]{0,15})?$' -and
        $priorityWrite.inputSchema.properties.episode.type -ceq 'integer' -and
        $priorityWrite.inputSchema.properties.episode.minimum -eq 0 -and $priorityWrite.inputSchema.properties.episode.maximum -eq 100000 -and
        $priorityWrite.inputSchema.properties.clear.type -ceq 'boolean') 'upload priority reads and local targeting require explicit scopes'
    $infoTool=$tools | Where-Object name -CEQ 'get_desktop_info'
    $stopTool=$tools | Where-Object name -CEQ 'stop_all_work'
    $shutdownTool=$tools | Where-Object name -CEQ 'shutdown_desktop'
    $pagesTool=$tools | Where-Object name -CEQ 'list_desktop_pages'
    $preferencesTool=$tools | Where-Object name -CEQ 'set_desktop_preferences'
    Check ($infoTool.annotations.readOnlyHint -eq $true -and $pagesTool.annotations.readOnlyHint -eq $true -and
        $stopTool.annotations.readOnlyHint -eq $false -and $shutdownTool.annotations.destructiveHint -eq $true -and
        (SameNames @($stopTool.inputSchema.required) @('expected_instance_id','expected_revision')) -and
        $shutdownTool.inputSchema.properties.expected_revision.pattern -ceq '^[0-9A-F]{64}$') 'desktop lifecycle tools separate reads, guarded stop and post-reply shutdown'
    Check ((SameNames @($preferencesTool.inputSchema.required) @('expected_version')) -and
        $preferencesTool.inputSchema.minProperties -eq 2 -and
        $preferencesTool.inputSchema.properties.pinned_pages.uniqueItems -eq $true -and
        $preferencesTool.inputSchema.properties.pinned_pages.maxItems -eq 6 -and
        @($preferencesTool.inputSchema.properties.startup_page.enum).Count -eq 8) 'desktop preferences expose a guarded partial update with exact native constraints'
    $unboundTool=$creatorTools | Where-Object {$_.name -eq 'list_unbound_creator_seasons'}
    $createTool=$creatorTools | Where-Object {$_.name -eq 'create_creator_season'}
    Check ((SameNames @($unboundTool.inputSchema.properties.PSObject.Properties.Name) @('offset','limit')) -and
        (SameNames @($unboundTool.inputSchema.required) @('offset','limit')) -and
        $unboundTool.inputSchema.properties.offset.type -ceq 'integer' -and $unboundTool.inputSchema.properties.offset.minimum -eq 0 -and
        $unboundTool.inputSchema.properties.limit.type -ceq 'integer' -and $unboundTool.inputSchema.properties.limit.minimum -eq 1 -and $unboundTool.inputSchema.properties.limit.maximum -eq 50 -and
        (SameNames @($createTool.inputSchema.properties.PSObject.Properties.Name) @('candidate_version','show_id','subject_id')) -and
        (SameNames @($createTool.inputSchema.required) @('candidate_version','show_id','subject_id')) -and
        $createTool.inputSchema.properties.candidate_version.pattern -ceq '^[A-Fa-f0-9]{64}$' -and
        $createTool.inputSchema.properties.candidate_version.minLength -eq 64 -and $createTool.inputSchema.properties.candidate_version.maxLength -eq 64 -and
        $createTool.inputSchema.properties.show_id.minLength -eq 1 -and $createTool.inputSchema.properties.show_id.maxLength -eq 128 -and
        $createTool.inputSchema.properties.subject_id.type -ceq 'integer' -and $createTool.inputSchema.properties.subject_id.minimum -eq 1 -and
        $createTool.annotations.readOnlyHint -eq $false -and $createTool.annotations.destructiveHint -eq $false -and $createTool.annotations.openWorldHint -eq $false) 'unbound season pagination and native creation expose exact candidate identity schemas'
    $operationStatus=$tools | Where-Object {$_.name -eq 'desktop_operation_status'}
    Check ($operationStatus.annotations.readOnlyHint -eq $true -and $operationStatus.inputSchema.additionalProperties -eq $false -and
        @($operationStatus.inputSchema.required).Count -eq 1 -and $operationStatus.inputSchema.required[0] -eq 'task_id' -and
        $operationStatus.inputSchema.properties.task_id.pattern -eq '^[A-Fa-f0-9]{32}$') 'native-confirmation operation status is read-only and requires a bounded task ID'
    $readTools=@($tools | Where-Object {$_.name -in @('workflow_status','recent_events','queue_snapshot')})
    $writeTools=@($tools | Where-Object {$_.name -in @('set_priority','move_queue_item','park_queue_item','restore_queue_item')})
    Check ($readTools.Count -eq 3 -and ($readTools | Where-Object {$_.annotations.readOnlyHint -ne $true}).Count -eq 0 -and
        $writeTools.Count -eq 4 -and ($writeTools | Where-Object {$_.annotations.readOnlyHint -ne $false -or $_.annotations.destructiveHint -ne $false -or $_.annotations.openWorldHint -ne $false}).Count -eq 0) 'queue edits are narrowly local and explicitly non-destructive'
    $workflowTools=@($tools | Where-Object {$_.name -in @('start_full_workflow','stop_full_workflow')})
    Check ($workflowTools.Count -eq 2 -and ($workflowTools | Where-Object {@($_.inputSchema.properties.PSObject.Properties).Count -ne 0 -or $_.inputSchema.additionalProperties -ne $false}).Count -eq 0 -and
        ($workflowTools | Where-Object {$_.annotations.readOnlyHint -ne $false}).Count -eq 0 -and
        ($workflowTools | Where-Object {$_.name -eq 'start_full_workflow' -and $_.annotations.openWorldHint -ne $true}).Count -eq 0) 'full-flow actions are exposed with strict no-argument schemas and public submission is marked open-world'
    $queue=$r.result.tools | Where-Object {$_.name -eq 'queue_snapshot'}
    Check ($null -ne $queue -and $queue.inputSchema.properties.item_offset.type -eq 'integer' -and
        $queue.inputSchema.properties.item_limit.maximum -eq 20 -and
        $queue.inputSchema.properties.group_offset.type -eq 'integer' -and
        $queue.inputSchema.properties.group_limit.maximum -eq 20) 'independently paged live queue snapshot schema with 20-row caps'
    $r=Request @{jsonrpc='2.0';id=5;method='tools/call';params=@{name='workflow_status';arguments=@{}}}
    Check ($r.result.isError -eq $false) 'live workflow status returns within deadline'
    $status=$r.result.structuredContent
    Check ((ValidIdentity $status.monitor) -and $status.monitor.appVersion -ceq $expectedAppVersion -and
        $status.monitor.processId -eq $proc.Id) 'workflow status identifies the launched MCP process and pipe protocol'
    if($ExpectUnavailablePipe){
        Check ($status.live.available -eq $false -and -not [string]::IsNullOrWhiteSpace([string]$status.live.error)) 'explicitly expected unavailable workflow pipe is reported'
        "SAFE FAILURE SUMMARY: $($status.live.error)"
    }else{
        if($status.live.available -ne $true){$summary=if($status.live.error){$status.live.error}else{'no nonsecret live error was returned'};throw "FAIL live desktop pipe unavailable: $summary"}
        Check ($status.live.available -eq $true -and $status.live.source -ceq 'live_desktop_pipe') 'live workflow status contains an available response from the running desktop'
        if($null -eq $status.live.identity){
            'LEGACY DESKTOP: live identity is unavailable; desktop version and protocol were not verified.'
        }else{
            Check (ValidIdentity $status.live.identity) 'live desktop identity reports a valid process and pipe protocol'
        }
    }
    Check ($status.persisted.current -eq $false) 'durable snapshot distinct from live state'
    $status|ConvertTo-Json -Depth 10 -Compress
    if(!$ExpectUnavailablePipe){
        $r=$null; $workflow=$null
        for($attempt=1;$attempt -le 8;$attempt++){
            $r=Request @{jsonrpc='2.0';id=14;method='tools/call';params=@{name='queue_snapshot';arguments=@{item_offset=0;item_limit=3;group_offset=0;group_limit=2}}}
            if($r.result.isError -eq $true){$summary=$r.result.content[0].text;throw "FAIL live queue snapshot request failed: $summary"}
            $workflow=$r.result.structuredContent
            if($workflow.available -eq $true){break}
            # Directory sync briefly makes the complete in-memory plan unavailable.
            # Retry that expected transient instead of reporting a false test failure.
            if([string]$workflow.reason -notmatch '账号目录尚未同步完成|同步中'){break}
            Start-Sleep -Milliseconds 500
        }
        Check ($r.result.isError -eq $false) 'queue snapshot responds without changing the workflow'
        if($workflow.available -ne $true){throw "FAIL live queue snapshot unavailable: $($workflow.reason)"}
        Check ($workflow.source -eq 'live_desktop_memory' -and $workflow.current -eq $true -and
            $null -ne $workflow.itemPage -and $null -ne $workflow.groupPage -and
            [int]$workflow.itemPage.offset -eq 0 -and [int]$workflow.groupPage.offset -eq 0 -and
            [int]$workflow.itemPage.limit -le 3 -and [int]$workflow.groupPage.limit -le 2 -and
            [int]$workflow.itemPage.total -eq [int]$workflow.totalCount -and
            [int]$workflow.groupPage.total -eq [int]$workflow.groupCount) 'queue snapshot provenance and independent pagination'
        $workflowJson=$workflow|ConvertTo-Json -Depth 20 -Compress
        Check ($workflowJson -notmatch '"accountUid"|[A-Za-z]:\\') 'queue snapshot omits account identifiers and absolute Windows paths'
        Check ($workflow.items.Count -eq [int]$workflow.itemPage.limit -and $workflow.items.Count -le 3 -and
            $workflow.groups.Count -eq [int]$workflow.groupPage.limit -and $workflow.groups.Count -le 2) 'available queue snapshot reports full counts and bounded page rows'
    }else{
        $r=Request @{jsonrpc='2.0';id=14;method='tools/call';params=@{name='queue_snapshot';arguments=@{item_offset=0;item_limit=3;group_offset=0;group_limit=2}}}
        $summary=if($r.result.isError -eq $true){[string]$r.result.content[0].text}else{[string]$r.result.structuredContent.reason}
        Check ($r.result.isError -eq $true -and -not [string]::IsNullOrWhiteSpace($summary)) 'explicitly expected unavailable queue pipe returns a bounded error'
        "SAFE QUEUE FAILURE SUMMARY: $summary"
    }
    $r=Request @{jsonrpc='2.0';id=15;method='tools/call';params=@{name='queue_snapshot';arguments=@{item_limit=21}}}
    Check ($r.result.isError -eq $true) 'queue item page hard cap enforced before pipe call'
    $r=Request @{jsonrpc='2.0';id=16;method='tools/call';params=@{name='queue_snapshot';arguments=@{group_limit=21}}}
    Check ($r.result.isError -eq $true) 'queue group page hard cap enforced before pipe call'
    $r=Request @{jsonrpc='2.0';id=6;method='tools/call';params=@{name='recent_events';arguments=@{limit=3}}}
    Check ($r.result.isError -eq $false -and $r.result.structuredContent.events.Count -le 3) 'bounded event page'
    $cursor=$r.result.structuredContent.next_after_id
    $r=Request @{jsonrpc='2.0';id=7;method='tools/call';params=@{name='recent_events';arguments=@{after_id=$cursor;limit=3}}}
    Check ($r.result.isError -eq $false) 'event cursor'
    $r=Request @{jsonrpc='2.0';id=8;method='tools/call';params=@{name='recent_events';arguments=@{limit=100}}}
    Check ($r.result.isError -eq $true) 'event limit enforced'
    $r=Request @{jsonrpc='2.0';id=19;method='tools/call';params=@{name='desktop_operation_status';arguments=@{task_id='00000000000000000000000000000000'}}}
    Check ($r.result.isError -eq $false -and $r.result.structuredContent.known -eq $false -and
        $r.result.structuredContent.state -eq 'unknown' -and $r.result.structuredContent.needs_recheck -eq $true -and
        $r.result.structuredContent.resubmitSafe -eq $false) 'unknown operation IDs require a live-state recheck and are never marked safe to resubmit'
    $r=Request @{jsonrpc='2.0';id=20;method='tools/call';params=@{name='desktop_operation_status';arguments=@{task_id='bad';extra=$true}}}
    Check ($r.result.isError -eq $true) 'operation status rejects malformed task IDs and extra fields'
    $r=Request @{jsonrpc='2.0';id=9;method='tools/call';params=@{name='workflow_status';arguments=@{write=$true}}}
    Check ($r.result.isError -eq $true) 'status arguments validated'
    $r=Request @{jsonrpc='2.0';id=17;method='tools/call';params=@{name='start_full_workflow';arguments=@{deleteOldPosts=$true}}}
    Check ($r.result.isError -eq $true) 'workflow start rejects unknown arguments before touching the desktop'
    $r=Request @{jsonrpc='2.0';id=18;method='tools/call';params=@{name='stop_full_workflow';arguments=@{force=$true}}}
    Check ($r.result.isError -eq $true) 'workflow stop rejects unknown arguments before touching the desktop'
    $r=Request @{jsonrpc='2.0';id=10;method='tools/call';params=@{name='queue_snapshot';arguments=@{item_limit=101}}}
    Check ($r.result.isError -eq $true) 'queue item page limit enforced'
    $r=Request @{jsonrpc='2.0';id=11;method='tools/call';params=@{name='queue_snapshot';arguments=@{remove=$true}}}
    Check ($r.result.isError -eq $true) 'queue snapshot rejects write arguments'
    $r=Request @{jsonrpc='2.0';id=12;method='tools/call';params=@{name='delete'}}
    Check ($r.result.isError -eq $true) 'write tool unavailable'
    $r=Request @{jsonrpc='1.0';id=13;method='ping'}
    Check ($null -ne $r.error) 'JSON-RPC version validated'
    $proc.StandardInput.Close()
    Check ($proc.WaitForExit(8000) -and $proc.ExitCode -eq 0) 'clean EOF exit'
    if($ExpectUnavailablePipe){'EXPECTED UNAVAILABLE PIPE: live readiness was not verified.'}
    "$count checks passed"
}finally{
    if(!$proc.HasExited){$proc.Kill()}
    $proc.Dispose()
}
