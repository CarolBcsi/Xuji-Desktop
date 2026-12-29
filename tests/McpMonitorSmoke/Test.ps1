param([string]$SmokeScript = (Join-Path $PSScriptRoot '..\..\scripts\Test-McpMonitor.ps1'))
$ErrorActionPreference = 'Stop'
$job = Join-Path ([IO.Path]::GetTempPath()) ('Xuji-Mcp-Smoke-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $job
$buildLog = Join-Path $job 'build.log'
& dotnet publish (Join-Path $PSScriptRoot 'Fixture\McpMonitorFixture.csproj') -c Release --no-self-contained -o (Join-Path $job 'fixture') *> $buildLog
if ($LASTEXITCODE) { throw "Fixture build failed. See $buildLog" }
$executable = Join-Path $job 'fixture\McpMonitorFixture.exe'
$cases = @(
    @{ Name = 'ready'; Success = $true; Match = 'checks passed' },
    @{ Name = 'legacy-version'; Match = 'FAIL legacy handshake reports the launched app version' },
    @{ Name = 'modern-version'; Match = 'FAIL modern discovery reports the launched app version' },
    @{ Name = 'modern-name'; Match = 'FAIL modern discovery reports the launched app version' },
    @{ Name = 'modern-meta-missing'; Match = 'FAIL modern discovery reports the launched app version' },
    @{ Name = 'modern-list-version'; Match = 'FAIL modern protocol request preserves server identity' },
    @{ Name = 'modern-response-protocol-missing'; Match = 'FAIL modern discovery response identifies the protocol' },
    @{ Name = 'modern-response-protocol'; Match = 'FAIL modern discovery response identifies the protocol' },
    @{ Name = 'protocol'; Match = 'FAIL modern protocol discovery' },
    @{ Name = 'protocol-missing'; Match = 'FAIL modern protocol discovery' },
    @{ Name = 'protocol-ignored'; Match = 'FAIL unsupported modern protocol rejected' },
    @{ Name = 'native-allowlist-missing'; Match = 'FAIL direct creator operations match the exact native-control allowlist' },
    @{ Name = 'native-direct-missing'; Match = 'FAIL direct creator operations match the exact native-control allowlist' },
    @{ Name = 'priority-implicit-clear'; Match = 'FAIL upload priority reads and local targeting require explicit scopes' },
    @{ Name = 'shutdown-unguarded'; Match = 'FAIL desktop lifecycle tools separate reads' },
    @{ Name = 'preferences-duplicates'; Match = 'FAIL desktop preferences expose a guarded partial update' },
    @{ Name = 'unbound-required'; Match = 'FAIL unbound season pagination and native creation expose exact candidate identity schemas' },
    @{ Name = 'create-old-schema'; Match = 'FAIL unbound season pagination and native creation expose exact candidate identity schemas' },
    @{ Name = 'create-destructive'; Match = 'FAIL unbound season pagination and native creation expose exact candidate identity schemas' },
    @{ Name = 'monitor-version'; Match = 'FAIL workflow status identifies the launched MCP process and pipe protocol' },
    @{ Name = 'monitor-process'; Match = 'FAIL workflow status identifies the launched MCP process and pipe protocol' },
    @{ Name = 'monitor-protocol'; Match = 'FAIL workflow status identifies the launched MCP process and pipe protocol' },
    @{ Name = 'monitor-missing'; Match = 'FAIL workflow status identifies the launched MCP process and pipe protocol' },
    @{ Name = 'legacy-desktop'; Success = $true; Match = 'LEGACY DESKTOP: live identity is unavailable' },
    @{ Name = 'live-protocol'; Match = 'FAIL live desktop identity reports a valid process and pipe protocol' },
    @{ Name = 'live-unavailable'; Match = 'FAIL live desktop pipe unavailable' },
    @{ Name = 'live-source'; Match = 'FAIL live workflow status contains an available response' },
    @{ Name = 'queue-unavailable'; Match = 'FAIL live queue snapshot unavailable' },
    @{ Name = 'queue-error'; Match = 'FAIL live queue snapshot request failed' },
    @{ Name = 'queue-sync-timeout'; Match = 'FAIL live queue snapshot unavailable'; QueueReads = 8 },
    @{ Name = 'queue-sync-ready'; Success = $true; Match = 'checks passed'; QueueReads = 6 },
    @{ Name = 'pipe-unavailable'; Unavailable = $true; Success = $true; Match = 'EXPECTED UNAVAILABLE PIPE: live readiness was not verified' }
)
$failed = 0
foreach ($case in $cases) {
    $trace = Join-Path $job ($case.Name + '.requests.txt')
    $start = [Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    foreach ($argument in @('-NoProfile', '-File', $SmokeScript, '-Executable', $executable)) { $start.ArgumentList.Add($argument) }
    if ($case.Unavailable) { $start.ArgumentList.Add('-ExpectUnavailablePipe') }
    $start.Environment['XUJI_MCP_SMOKE_SCENARIO'] = $case.Name
    $start.Environment['XUJI_MCP_SMOKE_TRACE'] = $trace
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) { $process.Kill($true); throw "Fixture scenario $($case.Name) timed out" }
        $output = $stdout.Result + $stderr.Result
        $output | Set-Content -LiteralPath (Join-Path $job ($case.Name + '.log')) -Encoding utf8
        $success = ($process.ExitCode -eq 0) -eq [bool]$case.Success -and $output -match $case.Match
        if ($null -ne $case.QueueReads) {
            $reads = @(Get-Content -LiteralPath $trace | Where-Object { $_ -eq 'tools/call queue_snapshot' }).Count
            $success = $success -and $reads -eq $case.QueueReads
        }
        if ($success) { "PASS $($case.Name)" } else { $failed++; "FAIL $($case.Name): exit $($process.ExitCode); expected $($case.Match)" }
    } finally { $process.Dispose() }
}
"Fixture evidence: $job"
if ($failed) { throw "$failed smoke regression fixtures failed" }
"$($cases.Count) isolated smoke regression fixtures passed"
