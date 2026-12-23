param(
 [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$')][string]$Version
)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 $v=[version]$Version
 if($v.Major -gt 255 -or $v.Minor -gt 255 -or $v.Build -gt 65535){throw 'MSI version out of range'}
 $out=Join-Path (Get-Location) "artifacts/setup-$Version"
 if(Test-Path -LiteralPath $out){throw "Never overwrite a release: $out"}
 $tools=Join-Path (Get-Location) 'artifacts/installer-tools'
 $wix=Join-Path $tools 'wix.exe'
 if(!(Test-Path -LiteralPath $wix)){
  dotnet tool install wix --version 5.0.2 --tool-path $tools
  if($LASTEXITCODE){throw 'WiX installation failed'}
 }
 $pkg=Join-Path $tools '.store/wix/5.0.2/wix/5.0.2/wix.5.0.2.nupkg'
 if((Get-FileHash -LiteralPath $pkg).Hash -ne 'F30EF0C74E2A986126539C5780BE93AC24E8136EAF723B1937B26272703AE173'){throw 'Unexpected WiX package'}
 $job=Join-Path (Get-Location) ("artifacts/pack-"+[guid]::NewGuid().ToString('N'))
 $payload=Join-Path $job 'payload'
 New-Item -ItemType Directory -Path $payload|Out-Null
 foreach($name in @('Desktop','Worker')){
  $project="src/Xuji.$name"
  $target=if($name -eq 'Desktop'){$payload}else{Join-Path $payload 'worker'}
  dotnet restore $project -r win-x64 --locked-mode
  if($LASTEXITCODE){throw "Locked restore failed: $name"}
  dotnet publish $project -c Release -r win-x64 --self-contained true --no-restore -p:Version=$Version -p:XujiRelease=$Version -p:DebugType=None -p:DebugSymbols=false -o $target
  if($LASTEXITCODE){throw "Publish failed: $name"}
 }
 $files=@(Get-ChildItem -LiteralPath $payload -File -Recurse | Sort-Object FullName)
 foreach($f in $files){
  if($f.Extension -notin '.exe','.dll','.json' -or ($f.Extension -eq '.json' -and $f.Name -notmatch '^Xuji\.(Desktop|Worker)\.(deps|runtimeconfig)\.json$')){throw "Unexpected payload: $f"}
 }
 # Local reference catalog covers application files; the external payload.csv also covers the catalog itself.
 $items=@($files|ForEach-Object{[pscustomobject]@{Path=$_.FullName.Substring($payload.Length+1);SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}})
 $catalog=Join-Path $payload 'Xuji.Install.json'
 [pscustomobject]@{Version=$Version; Files=$items}|ConvertTo-Json -Depth 4 -Compress|Set-Content -LiteralPath $catalog -Encoding utf8NoBOM
 $files+=Get-Item -LiteralPath $catalog
 $dirs=@($payload)+@(Get-ChildItem -LiteralPath $payload -Directory -Recurse|Sort-Object FullName|ForEach-Object FullName)
 $dirIds=@{}
 $xml=[Text.StringBuilder]::new()
 function AddXml([string]$s){[void]$xml.AppendLine($s)}
 function Esc([string]$s){[Security.SecurityElement]::Escape($s)}
 function Id([string]$s){
  $sha=[Security.Cryptography.SHA256]::Create()
  try {([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s.ToLowerInvariant())))).Replace('-','').Substring(0,32)}
  finally {$sha.Dispose()}
 }
 function Folder([string]$path){
  $key=Id ($path.Substring($payload.Length)+'_folder')
  $dirIds[$path]="D$key"
  $folderName=if($path -eq $payload){'XujiOffline'}else{Split-Path $path -Leaf}
  AddXml ('<Directory Id="D'+$key+'" Name="'+(Esc $folderName)+'">')
  foreach($sub in Get-ChildItem -LiteralPath $path -Directory|Sort-Object Name){Folder $sub.FullName}
  AddXml '</Directory>'
 }
 AddXml @"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
 <Package Name="序集 · 离线预览" Manufacturer="Xuji" Version="$Version" Language="2052" Codepage="936" Scope="perUser" UpgradeCode="C984515A-E277-4DBD-BDF9-7F2992E230CE" InstallerVersion="500">
  <SummaryInformation Description="序集 Windows x64 离线预览" Codepage="936"/>
  <MajorUpgrade Schedule="afterInstallInitialize" DowngradeErrorMessage="已安装较高版本的序集，请勿降级。"/>
  <MediaTemplate EmbedCab="yes" CompressionLevel="medium"/>
  <Property Id="MSIRESTARTMANAGERCONTROL" Value="Disable"/>
  <StandardDirectory Id="LocalAppDataFolder">
"@
 Folder $payload
 AddXml '</StandardDirectory>'
 AddXml '<StandardDirectory Id="ProgramMenuFolder"/>'
 AddXml '<Feature Id="DesktopFeature" Title="序集" Level="1">'
 foreach($dir in $dirs){
  $id=$dirIds[$dir]
  AddXml ('<Component Id="C'+$id+'" Guid="'+([guid]::ParseExact($id.Substring(1),'N').ToString('D'))+'" Directory="'+$id+'" Bitness="always64">')
  AddXml ('<RegistryValue Root="HKCU" Key="Software\Xuji\OfflineInstaller" Name="'+$id+'" Type="string" Value="[ProductVersion]" KeyPath="yes"/>')
  AddXml ('<RemoveFolder Id="R'+$id+'" On="uninstall"/>')
  foreach($f in $files|Where-Object DirectoryName -eq $dir){
   $fid='F'+(Id $f.FullName.Substring($payload.Length))
   if($f.Name -eq 'Xuji.Desktop.exe'){$fid='DesktopExe'}
   AddXml ('<File Id="'+$fid+'" Source="'+(Esc $f.FullName)+'"/>')
  }
  if($dir -eq $payload){
   AddXml ('<Shortcut Id="XujiMenu" Directory="ProgramMenuFolder" Name="序集（离线预览）" Target="[#DesktopExe]" WorkingDirectory="'+$id+'"/>')
  }
  AddXml '</Component>'
 }
 AddXml '</Feature></Package></Wix>'
 $source=Join-Path $job 'setup.wxs'
 $xml.ToString()|Set-Content -LiteralPath $source -Encoding utf8
 $msi=Join-Path $job "Xuji-Offline-$Version-x64.msi"
 & $wix build $source -arch x64 -pdbtype none -out $msi
 if($LASTEXITCODE){throw "WiX failed: $job"}
 & $wix msi validate $msi *> "evidence/msi-ice-$Version.txt"
 if($LASTEXITCODE){throw "ICE validation failed. See evidence/msi-ice-$Version.txt"}
 New-Item -ItemType Directory -Path $out|Out-Null
 Copy-Item -LiteralPath $msi -Destination $out
 $files|ForEach-Object{[pscustomobject]@{Path=$_.FullName.Substring($payload.Length+1);SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}}|Export-Csv (Join-Path $out 'payload.csv') -NoTypeInformation -Encoding utf8
 (Get-FileHash -LiteralPath $msi).Hash|Set-Content (Join-Path $out 'SHA256.txt') -Encoding ascii
 Write-Output "Built $out ($($files.Count) files)"
}finally{Pop-Location}
