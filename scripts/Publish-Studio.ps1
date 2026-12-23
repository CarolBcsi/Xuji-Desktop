param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Resources,
    [string]$ReviewResources
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$src=(Resolve-Path -LiteralPath $Resources).Path
$dest=Join-Path $root "artifacts/Creator-$Version"
if(Test-Path $dest){throw "Destination already exists: $dest"}
& "$PSScriptRoot/Test-StudioPackage.ps1" $src
$hash=(Get-FileHash (Join-Path $src 'initial.db')).Hash
$flags=@('-c','Release','-r','win-x64','--self-contained','true','--no-restore',"-p:Version=$Version","-p:XujiStudioSeedSha=$hash")
foreach($role in 'Desktop','Worker'){
    $target=if($role -eq 'Desktop'){$dest}else{Join-Path $dest 'worker'}
    dotnet publish "$root/src/Xuji.$role/Xuji.$role.csproj" @flags -o $target
    if($LASTEXITCODE -ne 0){throw "$role publish failed"}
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
    $link.TargetPath=Join-Path $dest 'Xuji.Desktop.exe'
    $link.WorkingDirectory=$dest
    $link.Arguments=$entry.Value
    $link.Save()
}
