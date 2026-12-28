param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$Tool,
    [hashtable]$Arguments = @{},
    [ValidateRange(1,660)][int]$TimeoutSeconds = 620
)
$ErrorActionPreference='Stop'
$start=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $Executable).Path)
$start.ArgumentList.Add('--mcp')
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
# Pass Chinese search text intact regardless of the Windows console code page.
$start.StandardInputEncoding=[System.Text.UTF8Encoding]::new($false)
$start.StandardOutputEncoding=[System.Text.UTF8Encoding]::new($false)
$proc=[Diagnostics.Process]::Start($start)
$stderr=$proc.StandardError.ReadToEndAsync()
function Invoke-Request([hashtable]$Request){
    $proc.StandardInput.WriteLine(($Request|ConvertTo-Json -Depth 20 -Compress))
    $read=$proc.StandardOutput.ReadLineAsync()
    if(!$read.Wait($TimeoutSeconds*1000)){throw 'MCP reply timed out. Check desktop state before any retry.'}
    $line=$read.Result
    if([string]::IsNullOrWhiteSpace($line)){ throw 'MCP returned no response.' }
    return $line | ConvertFrom-Json
}
try {
    $null=Invoke-Request @{jsonrpc='2.0';id=1;method='initialize';params=@{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='codex-live';version='1'}}}
    $proc.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $result=Invoke-Request @{jsonrpc='2.0';id=2;method='tools/call';params=@{name=$Tool;arguments=$Arguments}}
    $result | ConvertTo-Json -Depth 30
}
finally {
    try {
        $proc.StandardInput.Close()
        if(!$proc.WaitForExit(1500)){$proc.Kill()}
    }finally{$proc.Dispose()}
}
