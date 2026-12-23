param([Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 function Assert($ok,[string]$msg){if(!$ok){throw $msg};Write-Output "PASS $msg"}
 $release=(Resolve-Path "artifacts/setup-$Version").Path
 $msi=Join-Path $release "Xuji-Offline-$Version-x64.msi"
 Assert ((Get-FileHash -LiteralPath $msi).Hash -eq (Get-Content "$release/SHA256.txt" -First 1)) 'MSI hash'
 $wi=New-Object -ComObject WindowsInstaller.Installer
 $db=$wi.OpenDatabase($msi,0)
 function Rows([string]$table){
  $view=$db.OpenView("SELECT * FROM $table");[void]$view.Execute()
  while($row=$view.Fetch()){,$row}
 }
 $props=@{}
 foreach($r in Rows Property){$props[$r.StringData(1)]=$r.StringData(2)}
 Assert (!$props['ALLUSERS'] -and $props.ProductVersion -eq $Version -and $props.ProductLanguage -eq '2052') 'Chinese per-user version'
 Assert ($props.UpgradeCode -eq '{C984515A-E277-4DBD-BDF9-7F2992E230CE}') 'Stable UpgradeCode'
 $rules=@(Rows Upgrade)
 Assert (@($rules|Where-Object {$_.StringData(3) -eq $Version -and $_.StringData(7) -eq 'WIX_UPGRADE_DETECTED'}).Count -eq 1) 'Upgrade targets older releases'
 Assert (@(Rows LaunchCondition|Where-Object {$_.StringData(1) -eq 'NOT WIX_DOWNGRADE_DETECTED'}).Count -eq 1) 'Downgrade rejected'
 $directories=@{}
 foreach($r in Rows Directory){$directories[$r.StringData(1)]=$r.StringData(3).Split('|')[-1]}
 Assert ($directories.Values -contains 'XujiOffline' -and $directories.Values -notcontains 'OfflinePreview') 'Application folder separate from data'
 foreach($r in Rows RemoveFile){
  if($r.StringData(3) -or $r.StringData(5) -ne '2' -or !$directories.ContainsKey($r.StringData(4))){throw 'Unrecognized cleanup action'}
 }
 Assert (@(Rows Registry|Where-Object {$_.StringData(3) -ne 'Software\Xuji\OfflineInstaller' -or $_.StringData(2) -ne '1'}).Count -eq 0) 'Only installer HKCU keys'
 Assert (@(Rows Shortcut|Where-Object {$_.StringData(5) -eq '[#DesktopExe]'}).Count -eq 1) 'One Start menu shortcut'
 $tmp=Join-Path (Get-Location) ('artifacts/msi-audit-'+[guid]::NewGuid().ToString('N'))
 New-Item -ItemType Directory -Path $tmp|Out-Null
 # Administrative image only: no product registration or installation on the workstation.
 $p=Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -WindowStyle Hidden -ArgumentList ('/a "'+$msi+'" /qn /norestart TARGETDIR="'+$tmp+'" /L*v "'+$tmp+'\extract.log"') -Wait -PassThru
 Assert ($p.ExitCode -eq 0) "Administrative extraction exit $($p.ExitCode) in $tmp"
 $exe=Get-ChildItem $tmp -Recurse -File -Filter Xuji.Desktop.exe
 Assert (@($exe).Count -eq 1) 'Desktop present'
 $root=$exe.Directory.FullName
 $manifest=@(Import-Csv "$release/payload.csv")
 Assert (@(Get-ChildItem $root -File -Recurse).Count -eq $manifest.Count) 'File count'
 foreach($f in $manifest){
  $path=Join-Path $root $f.Path
  if((Get-FileHash -LiteralPath $path).Hash -ne $f.SHA256){throw "Bad hash $path"}
 }
 Write-Output "PASS $($manifest.Count) extracted file hashes"
 $worker=Join-Path $root 'worker/Xuji.Worker.exe'
 dotnet run --project tests/Xuji.Tests -c Release -- --installed-worker $worker $Version *> "evidence/msi-worker-$Version.txt"
 Assert ($LASTEXITCODE -eq 0) 'Extracted Worker isolated process'
}finally{Pop-Location}



