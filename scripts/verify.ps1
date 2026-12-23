param([Parameter(Mandatory)][string]$Ffmpeg,[Parameter(Mandatory)][string]$Ffprobe)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 dotnet build src/Xuji.Worker -c Release
 if($LASTEXITCODE){throw 'Worker build failed'}
 dotnet build src/Xuji.Desktop -c Release
 if($LASTEXITCODE){throw 'Desktop build failed'}
 dotnet run --project tests/Xuji.UiTests -c Release -- src/Xuji.Worker/bin/Release/net10.0/Xuji.Worker.exe *> "evidence/verify-ui.txt"
 if($LASTEXITCODE){throw 'WPF tests failed; see evidence/verify-ui.txt'}
 Write-Output 'PASS ui'
 dotnet run --project tests/Xuji.UiTests -c Release --no-build -- --shelf-play $Ffmpeg *> "evidence/verify-shelf-play.txt"
 if($LASTEXITCODE){throw 'Local preview / shelf UI failed; see evidence/verify-shelf-play.txt'}
 Write-Output 'PASS shelf-play'
 dotnet run --project tests/Xuji.UiTests -c Release --no-build -- --watch-ui *> "evidence/verify-watch-ui.txt"
 if($LASTEXITCODE){throw 'Schedule / source inbox UI failed; see evidence/verify-watch-ui.txt'}
 Write-Output 'PASS watch-ui'
 dotnet run --project tests/Xuji.UiTests -c Release --no-build -- --mirror-ui $Ffmpeg *> "evidence/verify-mirror-ui.txt"
 if($LASTEXITCODE){throw 'Mirror UI failed; see evidence/verify-mirror-ui.txt'}
 Write-Output 'PASS mirror-ui'
 foreach($label in 'edition47-ui','edition47-entry','proof46-ui','proof46-entry','sub45-ui','sub45-entry','route44-ui','route44-order','lab43-ui','lab43-ui-run','lab43-ui-cancel','receive42-ui','receive42-enroll','receive42-history','health41-ui','health41-repair','week40-ui','week40-sweep','desk39-play','desk39-ui','sweep38-author','sweep38-ui','drill37-ui','batch36-author','batch36-ui'){
    $opt=@('--'+$label)
    if($label -like 'proof46-*'){$opt+=@('docs/整周演练','src/Xuji.Worker/bin/Release/net10.0/Xuji.Worker.exe',$Ffmpeg)}
    if($label -like 'edition47-*' -or $label -like 'sub45-*'){$opt+=@('docs/整周演练',$Ffmpeg)}
    if($label -like 'route44-*'){$opt+=@('docs/整周演练',$Ffmpeg)}
    if($label -like 'lab43-*'){$opt+=@('src/Xuji.Worker/bin/Release/net10.0/Xuji.Worker.exe',$Ffmpeg)}
    if($label -like 'receive42-*'){$opt+=@('docs/整周演练',$Ffmpeg)}
    if($label -like 'week40-*' -or $label -like 'health41-*'){$opt+='docs/整周演练'}
    if($label -like 'sweep38-*' -or $label -eq 'desk39-ui'){$opt+='docs/联搜演练'}
    if($label -in 'batch36-ui','desk39-play'){$opt+=$Ffmpeg}
    dotnet run --project tests/Xuji.UiTests -c Release --no-build -- @opt *> "evidence/verify-$label.txt"
    if($LASTEXITCODE){throw "Batch WPF failed: $label"}
    Write-Output "PASS $label"
 }
 $worker='src/Xuji.Worker/bin/Release/net10.0/Xuji.Worker.exe'
 $runs=@(
  @{Name='base';Args=@()},
  @{Name='edition47';Args=@('--edition47','docs/整周演练',$worker,$Ffmpeg)},
  @{Name='proof46';Args=@('--proof46','docs/整周演练',$worker,$Ffmpeg)},
  @{Name='sub45';Args=@('--sub45','docs/整周演练',$Ffmpeg)},
  @{Name='sub45-worker';Args=@('--sub45-worker','docs/整周演练',$worker,$Ffmpeg)},
  @{Name='route44';Args=@('--route44','docs/整周演练',$Ffmpeg)},
  @{Name='route44-worker';Args=@('--route44-worker','docs/整周演练',$worker,$Ffmpeg)},
  @{Name='lab43';Args=@('--lab43')},
  @{Name='lab43-exit';Args=@('--lab43-exit',$worker)},
  @{Name='lab43-cancel';Args=@('--lab43-cancel',$worker,$Ffmpeg)},
  @{Name='lab43-guard';Args=@('--lab43-guard',$worker,$Ffmpeg)},
  @{Name='lab43-flow';Args=@('--lab43-flow',$worker,$Ffmpeg)},
  @{Name='lab43-restore';Args=@('--lab43-restore',$worker,$Ffmpeg)},
  @{Name='receive42';Args=@('--receive42','docs/整周演练',$Ffmpeg)},
  @{Name='receive42-worker';Args=@('--receive42-worker','docs/整周演练',$worker,$Ffmpeg)},
  @{Name='health41-worker';Args=@('--health41-worker','docs/整周演练',$worker)},
  @{Name='health41';Args=@('--health41','docs/整周演练')},
  @{Name='week40';Args=@('--week40','docs/整周演练')},
  @{Name='week40-worker';Args=@('--week40-worker','docs/整周演练',$worker)},
  @{Name='desk39';Args=@('--desk39','docs/联搜演练')},
  @{Name='desk39-worker';Args=@('--desk39-worker','docs/联搜演练',$worker,$Ffmpeg)},
  @{Name='sweep38';Args=@('--sweep38','docs/联搜演练')},
  @{Name='sweep38-worker';Args=@('--sweep38-worker','docs/联搜演练',$worker,$Ffmpeg)},
  @{Name='drill37-tests';Args=@('--drill37-tests')},
  @{Name='drill37-worker';Args=@('--drill37-worker',$worker,$Ffmpeg)},
  @{Name='shelf-examples';Args=@('--shelf-examples','docs/多源样例')},
  @{Name='mirror-examples';Args=@('--mirror-examples','docs/附件镜像演练')},
  @{Name='batch36-files';Args=@('--batch36-files')},
  @{Name='batch36-guards';Args=@('--batch36-guards',$Ffmpeg)},
  @{Name='batch36-examples';Args=@('--batch36-examples',$worker,$Ffmpeg,'docs/批量镜像演练')},
  @{Name='batch36-worker';Args=@('--batch36-worker',$worker,$Ffmpeg)},
  @{Name='mirror-tests';Args=@('--mirror-tests')},
  @{Name='mirror-guards';Args=@('--mirror-guards',$Ffmpeg)},
  @{Name='mirror-worker';Args=@('--mirror-worker',$worker,$Ffmpeg)},
  @{Name='watch-tests';Args=@('--watch-tests')},
  @{Name='watch-guard';Args=@('--watch-guard',$Ffmpeg)},
  @{Name='watch-worker';Args=@('--watch-worker',$worker,$Ffmpeg)},
  @{Name='large-transfer';Args=@('--large-transfer')},
  @{Name='worker';Args=@('--worker',$worker)},
  @{Name='recovery';Args=@('--recovery-worker',$worker)},
  @{Name='media';Args=@('--media',$Ffmpeg,$Ffprobe)},
  @{Name='intake-worker';Args=@('--intake-worker',$worker,$Ffmpeg,$Ffprobe)},
  @{Name='media-worker';Args=@('--media-worker',$worker,$Ffmpeg,$Ffprobe)}
 )
 dotnet build tests/Xuji.Tests -c Release
 if($LASTEXITCODE){throw 'Test suite build failed'}
 foreach($run in $runs){
  $arguments=$run.Args
  dotnet run --project tests/Xuji.Tests -c Release --no-build -- @arguments *> "evidence/verify-$($run.Name).txt"
  if($LASTEXITCODE){throw "Failed: $($run.Name), see evidence/verify-$($run.Name).txt"}
  Write-Output "PASS $($run.Name)"
 }
}finally{Pop-Location}
