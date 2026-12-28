param([Parameter(Mandatory=$true)][string]$Executable,[int]$Seconds=120,[int]$Interval=10)
$ErrorActionPreference='Stop'
$start=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $Executable).Path)
$start.ArgumentList.Add('--mcp');$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
$proc=[Diagnostics.Process]::Start($start)
function Call([int]$id,[string]$name,[hashtable]$arguments=@{}){
  $req=@{jsonrpc='2.0';id=$id;method='tools/call';params=@{name=$name;arguments=$arguments}}
  $proc.StandardInput.WriteLine(($req|ConvertTo-Json -Depth 20 -Compress))
  $line=$proc.StandardOutput.ReadLine(); if(!$line){throw 'MCP stdout closed'}
  return ($line|ConvertFrom-Json)
}
try{
  $init=@{jsonrpc='2.0';id=1;method='initialize';params=@{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='codex-monitor';version='1'}}}
  $proc.StandardInput.WriteLine(($init|ConvertTo-Json -Depth 20 -Compress));$null=$proc.StandardOutput.ReadLine()
  $proc.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
  $deadline=(Get-Date).AddSeconds($Seconds);$id=10
  while((Get-Date) -lt $deadline){
    $s=(Call -id $id -name 'workflow_status' -arguments @{}).result.structuredContent;$id++
    $q=(Call -id $id -name 'queue_snapshot' -arguments @{item_offset=0;item_limit=5;group_offset=0;group_limit=5}).result.structuredContent;$id++
    [pscustomobject]@{at=(Get-Date).ToString('HH:mm:ss');state=$s.live.state;armed=$s.live.armed;paused=$s.live.workflow.gate.globalPaused;start=$s.live.workflow.startRequest.state;render=($s.live.workflow.stages|? stage -eq 'render').state;upload=($s.live.workflow.stages|? stage -eq 'upload').state;receipts=$s.live.receiptCount;queueAvailable=$q.available;executable=$q.executableCount;waitingRender=$q.waitingRenderCount;items=(@($q.items).Count)}|ConvertTo-Json -Compress
    Start-Sleep -Seconds $Interval
  }
} finally {if($proc -and !$proc.HasExited){$proc.Kill();$proc.Dispose()}}
