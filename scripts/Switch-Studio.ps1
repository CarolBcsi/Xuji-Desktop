#requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [ValidateSet('Check','Pin','Switch','Verify')][string]$Mode='Check',
    [switch]$ExpectStopped,
    [switch]$StartMinimized
)
$ErrorActionPreference='Stop'
$artifacts=Join-Path (Split-Path $PSScriptRoot) 'artifacts'
$package=Join-Path $artifacts "Creator-$Version"
$exe=Join-Path $package 'Xuji.Desktop.exe'
$worker=Join-Path $package 'worker\Xuji.Worker.exe'
$pointer=Join-Path $artifacts 'studio.active'
$pattern='^'+[regex]::Escape($artifacts)+'\\Creator-([0-9]+\.[0-9]+\.[0-9]+)\\(Xuji\.Desktop|worker\\Xuji\.Worker)\.exe$'

function Inventory {
    foreach($entry in Get-CimInstance Win32_Process -Filter "Name='Xuji.Desktop.exe' OR Name='Xuji.Worker.exe'"){
        $file=$entry.ExecutablePath
        if(!$file -or !$entry.CommandLine -or $file -notmatch $pattern){
            throw "Unknown Xuji process (PID $($entry.ProcessId)); refusing to touch it or start a competing desktop."
        }
        $release=$Matches[1]
        $role=if($entry.Name -eq 'Xuji.Worker.exe'){'Worker'}
            elseif($entry.CommandLine -match '^\s*(?:"[^"]+"|\S+)\s+--mcp\s*$'){'MCP'}
            else{'Desktop'}
        [pscustomobject]@{Role=$role;Release=$release;Id=[int]$entry.ProcessId;Parent=$entry.ParentProcessId;
            File=$file;Started=$entry.CreationDate;CommandLine=$entry.CommandLine}
    }
}

function Read-Native([string]$file,[string]$tool,[hashtable]$values=@{}){
    $response=(& "$PSScriptRoot/Invoke-McpOnce.ps1" -Executable $file -Tool $tool -Arguments $values -TimeoutSeconds 24 | ConvertFrom-Json).result
    if($response.isError -or !$response.structuredContent){throw "$tool returned no verified response."}
    $response.structuredContent
}

function Set-Release {
    $temp=$pointer+'.'+[guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($temp,$Version,[Text.Encoding]::ASCII)
    [IO.File]::Move($temp,$pointer,$true)
}

function Update-StudioLinks {
    $shell=New-Object -ComObject WScript.Shell
    foreach($link in Get-ChildItem -LiteralPath (Split-Path $PSScriptRoot) -Filter '*.lnk' -File){
        if($link.Attributes -band [IO.FileAttributes]::ReparsePoint){continue}
        $shortcut=$shell.CreateShortcut($link.FullName)
        if($shortcut.TargetPath -notmatch $pattern -or $Matches[2] -ne 'Xuji.Desktop' -or
            $shortcut.Arguments -notin '','--creator','--sources','--anich','--local' -or
            ($shortcut.TargetPath -eq $exe -and $shortcut.WorkingDirectory -eq $package)){continue}
        if($Mode -eq 'Verify'){throw "Stale Studio shortcut: $($link.Name)"}
        $shortcut.TargetPath=$exe
        $shortcut.WorkingDirectory=$package
        $shortcut.Save()
    }
}

function Assert-ExpectedStopped($live) {
    if(!$ExpectStopped){return}
    $work=$live.snapshot.work
    if($live.snapshot.control.intent -cne 'stopped' -or $work.worker.running -ne $false -or
       $work.creator.armed -ne $false -or $work.creator.startRequested -ne $false -or $work.creator.busy -ne $false -or
       $work.creator.active -or $work.source.downloadsRunning -ne $false -or $work.source.active -or
       $live.snapshot.shell.ownedWorkspaces -ne 0 -or $live.snapshot.shell.stopping -or $live.snapshot.shell.exiting){
        throw 'Expected a stopped, idle workspace. No workflow change was requested.'
    }
    foreach($stage in 'scan','render','discovery','recovery'){
        if($work.$stage.present -ne $false){throw "Unconfirmed or active local work ($stage)."}
    }
}

function Assert-Current {
    $rows=@(Inventory)
    if(@($rows | Where-Object Release -ne $Version).Count){throw 'Another build is still running.'}
    $desks=@($rows | Where-Object Role -eq Desktop)
    $workers=@($rows | Where-Object Role -eq Worker)
    if($desks.Count -ne 1 -or $desks[0].File -ne $exe){throw 'Expected exactly one matching Desktop.'}
    if($workers.Count -gt 1 -or ($workers.Count -eq 1 -and $workers[0].File -ne $worker)){
        throw 'Unexpected Worker process.'
    }
    if($ExpectStopped -and $workers.Count){throw 'Worker observed despite the stopped-workflow check.'}
    if($Mode -eq 'Verify' -and !$ExpectStopped -and $workers.Count -ne 1){throw 'No Worker observed yet. Check the full workflow state.'}
    $deadline=[datetime]::UtcNow.AddMinutes(3)
    $instance=$null
    do{
        $live=Read-Native $exe 'get_desktop_info'
        if(!$live.current -or !$live.accepted -or $live.identity.processId -ne $desks[0].Id -or
            !$live.identity.instanceId -or ($instance -and $instance -cne $live.identity.instanceId) -or
            $live.identity.appVersion -cne $Version -or $live.identity.buildKind -ne 'installed' -or
            $live.identity.pipeProtocolVersion -ne 'creator-pipe-v1' -or
            ($Mode -eq 'Verify' -and !$ExpectStopped -and !$live.snapshot.work.worker.running)){
            throw 'The live Studio pipe does not confirm the expected process or Worker.'
        }
        if([IO.File]::ReadAllText($pointer).Trim() -cne $Version){throw 'Stale MCP release pointer.'}
        if(!$instance){
            $instance=$live.identity.instanceId
            Update-StudioLinks
        }
        # Restoring a signed-in workspace triggers a read of the directory.
        # Wait for that specific instance without restarting or arming it.
        $work=$live.snapshot.work
        if(!$ExpectStopped -or $live.snapshot.control.intent -cne 'stopped' -or $work.worker.running -ne $false -or
            $work.creator.armed -ne $false -or $work.creator.startRequested -ne $false -or
            !($work.creator.busy -or $work.creator.active) -or [datetime]::UtcNow -ge $deadline){break}
        Start-Sleep -Milliseconds 2000
    }while($true)
    Assert-ExpectedStopped $live
    $rows
}

function Assert-WorkflowIdle($status,$creator) {
    if($creator.busy -or $status.busy -or $status.state -eq 'transferring'){
        throw 'Studio is busy. Wait for in-flight work and receipts before switching.'
    }
    if($creator.workspaceOpen -eq $false -and $status.state -eq 'offline'){return}
    $stages=$status.workflow.stages
    if(!$status.workflow.current -or 'upload' -notin $stages.stage -or
        'revision' -notin $stages.stage -or 'membership' -notin $stages.stage){
        throw 'Cannot confirm current upload, revision and membership activity.'
    }
    # splitUpload exists only while the parallel job owns its transfer,
    # including the gap between the last PUT and the final submission.
    foreach($entry in $stages){
        if(($entry.stage -in 'upload','splitUpload','revision','membership' -and $entry.active -ne $false) -or
            ($entry.stage -eq 'membership' -and $entry.state -eq 'reconciling')){
            throw "Remote work in progress or unconfirmed ($($entry.stage)). Wait for the current receipt."
        }
    }
}

function Switch-Release {
    $rows=@(Inventory)
    $desks=@($rows | Where-Object Role -eq Desktop)
    if($desks.Count -gt 1){throw 'More than one UI or command client is open; native shutdown target is ambiguous.'}
    $old=@($rows | Where-Object { $_.Role -ne 'MCP' -and $_.Release -ne $Version })
    if($Mode -eq 'Pin'){
        if($old.Count){throw 'Refusing to pin MCP to a different live release.'}
        Set-Release
        return
    }
    if($desks.Count -eq 1 -and $desks[0].Release -ne $Version){
        $desk=$desks[0]
        # Pin the revision before checking the stages. Native shutdown
        # rejects changes to those stages after this observation.
        $live=Read-Native $desk.File 'get_desktop_info'
        if(!$live.accepted -or !$live.current -or $live.identity.processId -ne $desk.Id -or
            $live.identity.appVersion -cne $desk.Release){throw 'Old Desktop identity not confirmed.'}
        Assert-ExpectedStopped $live
        $status=(Read-Native $desk.File 'workflow_status').live
        if(!$status.available -or $status.identity.processId -ne $desk.Id -or
            !$live.identity.instanceId -or $status.identity.instanceId -cne $live.identity.instanceId){
            throw 'Live workflow does not match the desktop instance.'
        }
        Assert-WorkflowIdle $status $live.snapshot.work.creator
        $stop=Read-Native $desk.File 'shutdown_desktop' @{
            expected_instance_id=$live.identity.instanceId
            expected_revision=$live.snapshot.revision
        }
        if(!$stop.accepted){throw "Native shutdown declined: $($stop.state)"}
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while((Inventory | Where-Object Role -ne MCP) -and [datetime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 300}
    }
    $remaining=@(Inventory | Where-Object { $_.Role -ne 'MCP' -and $_.Release -ne $Version })
    if($remaining.Count){throw 'Old Desktop or Worker has not exited. Not launching a new build.'}
    # The stable proxy reads this pointer on the next request. Only retire
    # exact, obsolete --mcp children, never a Desktop or worker by process name.
    foreach($proxy in Inventory | Where-Object { $_.Role -eq 'MCP' -and $_.Release -ne $Version }){
        $proc=Get-Process -Id $proxy.Id -ErrorAction SilentlyContinue
        if(!$proc){continue}
        try {
            if($proc.Path -ne $proxy.File -or [math]::Abs(($proc.StartTime-$proxy.Started).TotalMilliseconds) -gt 1){
                throw 'Monitor PID was reused.'
            }
            if(!$proc.HasExited){
                $proc.Kill()
                if(!$proc.WaitForExit(3000)){throw 'The old monitor did not exit.'}
            }
        }finally{$proc.Dispose()}
    }
    $rows=@(Inventory)
    if($rows | Where-Object Release -ne $Version){throw 'Old build respawned; refusing to start.'}
    if(!($rows | Where-Object Role -eq Desktop) -and ($rows | Where-Object Role -eq Worker)){throw 'Orphaned Worker observed.'}
    # Only publish the new pointer after every old process has exited.
    Write-Verbose ("{0:o} prior processes retired, activating {1}" -f (Get-Date),$Version)
    Set-Release
    $rows=@(Inventory)
    if($rows | Where-Object Release -ne $Version){throw 'Old build returned during activation. Not starting a desktop.'}
    if(!($rows | Where-Object Role -eq Desktop)){
        if($rows | Where-Object Role -eq Worker){throw 'Orphaned Worker observed.'}
        $style=if($StartMinimized){'Minimized'}else{'Normal'}
        $desk=Start-Process -FilePath $exe -WorkingDirectory $package -ArgumentList '--creator' -WindowStyle $style -PassThru
        if($desk.WaitForExit(1200)){throw 'Desktop exited at startup.'}
    }
    Assert-Current
}

$gate=[Threading.Mutex]::new($false,'Local\Xuji-Studio-Release-Switch')
try{
    try{$locked=$gate.WaitOne(0)}catch [Threading.AbandonedMutexException]{$locked=$true}
    if(!$locked){throw 'A Studio release switch is already running.'}
    foreach($path in $artifacts,$package,$exe,(Split-Path $worker),$worker){
        if((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected link: $path"}
    }
    & "$PSScriptRoot/Test-StudioPackage.ps1" $package
    if(([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion -split '\+',2)[0] -cne $Version){
        throw 'Package folder does not match the product version.'
    }
    switch($Mode){
        'Check' { Inventory }
        'Verify' { Assert-Current }
        default { Switch-Release }
    }
}finally{
    if($locked){$gate.ReleaseMutex()}
    $gate.Dispose()
}
