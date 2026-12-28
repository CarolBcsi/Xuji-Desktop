param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Resources,
    [string]$ReviewResources
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$src=(Resolve-Path -LiteralPath $Resources).Path
$artifacts=(Resolve-Path -LiteralPath (Join-Path $root 'artifacts')).Path
$release=Join-Path $artifacts "Creator-$Version"
if(Test-Path -LiteralPath $release){throw "Destination already exists: $release"}
# Incomplete packages must not be discoverable by the desktop or the MCP broker.
$dest=Join-Path $artifacts (".staging-$Version-"+[guid]::NewGuid().ToString('N'))
& "$PSScriptRoot/Test-StudioPackage.ps1" $src
$hash=(Get-FileHash (Join-Path $src 'initial.db')).Hash
$flags=@('-c','Release','-r','win-x64','--self-contained','true','--no-restore',"-p:Version=$Version","-p:XujiStudioSeedSha=$hash")
foreach($role in 'Desktop','Worker'){
    $target=if($role -eq 'Desktop'){$dest}else{Join-Path $dest 'worker'}
    # Build Core once. The Worker receives the identical self-contained target
    # produced for Desktop. Test-StudioPackage also verifies the bytes on disk.
    $references=if($role -eq 'Worker'){'-p:BuildProjectReferences=false'}else{'-p:BuildProjectReferences=true'}
    dotnet publish "$root/src/Xuji.$role/Xuji.$role.csproj" @flags $references -o $target
    if($LASTEXITCODE -ne 0){throw "$role publish failed"}
}
if([version]$Version -ge [version]'0.56.38'){
    & "$PSScriptRoot/Publish-Mosaic.ps1" -Version $Version -Destination (Join-Path $dest 'tools/mosaic')
}
foreach($file in 'initial.db','creator-titles.json','tracking-report.json','LICENSE-QRCoder.txt'){
    Copy-Item -LiteralPath (Join-Path $src $file) -Destination $dest
}
if(!$ReviewResources){$ReviewResources=$src}
foreach($name in 'bangumi-review.json','creator-receipts.json'){
    $path=Join-Path $ReviewResources $name
    if(Test-Path -LiteralPath $path -PathType Leaf){Copy-Item -LiteralPath $path -Destination $dest}
}
& "$PSScriptRoot/Test-StudioPackage.ps1" $dest
$shell=New-Object -ComObject WScript.Shell
foreach($entry in @{'打开序集'='';'Bangumi全流程'='--creator';'来源与黑名单'='--sources';'AniCh账号与分集'='--anich';'仅打开工作台'='--local'}.GetEnumerator()){
    $link=$shell.CreateShortcut((Join-Path $dest "序集 - $($entry.Key).lnk"))
    $link.TargetPath=Join-Path $release 'Xuji.Desktop.exe'
    $link.WorkingDirectory=$release
    $link.Arguments=$entry.Value
    $link.Save()
}

$staging=Get-Item -LiteralPath $dest
if($staging.Parent.FullName -ne $artifacts -or $staging.Name -notlike ".staging-$Version-*" -or
    ($staging.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    [IO.Path]::GetDirectoryName($release) -ne $artifacts -or (Test-Path -LiteralPath $release)){
    throw 'Package paths changed before publication.'
}
Rename-Item -LiteralPath $staging.FullName -NewName "Creator-$Version" -ErrorAction Stop
"Published $release"
