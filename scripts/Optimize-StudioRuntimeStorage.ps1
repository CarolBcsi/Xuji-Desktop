# Operates on individual runtime DLLs in inactive development releases.
# Never marks a directory for compression and never removes a file.
[CmdletBinding()]
param(
    [ValidateSet('Preview','Compress','Restore')][string]$Mode='Preview',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidateRange(1,1000)][int]$KeepNewest=5
)
$ErrorActionPreference='Stop'
$root=Get-Item -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'artifacts')
$pointer=Join-Path $root.FullName 'studio.active'
$compact=Join-Path $env:SystemRoot 'System32\compact.exe'
$registry=Join-Path $root.FullName '.runtime-storage'
$compressed=[IO.FileAttributes]::Compressed
$unsafe=[IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Encrypted -bor
    [IO.FileAttributes]::Offline -bor [IO.FileAttributes]::SparseFile -bor [IO.FileAttributes]::ReadOnly
function Test-StudioStorageEntry($Item) {
    $null -ne $Item -and ($Item.Attributes -band $unsafe) -eq 0 -and !$Item.LinkType
}
function Read-StudioStorageVersion([string]$Path) {
    $file=Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if(!$file -or $file.PSIsContainer -or !(Test-StudioStorageEntry $file)){return ''}
    return ($file.VersionInfo.ProductVersion -split '[+-]',2)[0]
}
function Test-StudioStoragePackage($Folder) {
    if(!(Test-StudioStorageEntry $Folder) -or $Folder.Parent.FullName -ne $root.FullName -or
        $Folder.Name -cnotmatch '^Creator-\d+\.\d+\.\d+$'){return $false}
    $build=$Folder.Name.Substring(8)
    return (Read-StudioStorageVersion (Join-Path $Folder.FullName 'Xuji.Desktop.exe')) -ceq $build -and
        (Read-StudioStorageVersion (Join-Path $Folder.FullName 'Xuji.Core.dll')) -ceq $build
}
function Get-StudioStorageRuntime($Folder) {
    # Only these three paths are produced by Publish-Studio. Exclude models,
    # user settings and application-specific files, including all Xuji binaries.
    foreach($relative in @('','worker','tools\mosaic')){
        $dir=$Folder
        if($relative){
            foreach($part in $relative.Split('\')){
                $dir=Get-Item -LiteralPath (Join-Path $dir.FullName $part) -ErrorAction SilentlyContinue
                if(!(Test-StudioStorageEntry $dir) -or !$dir.PSIsContainer){$dir=$null;break}
            }
        }
        if(!$dir){continue}
        foreach($f in Get-ChildItem -LiteralPath $dir.FullName -Filter '*.dll' -File){
            if($f.Length -lt 256KB -or $f.Name -like 'Xuji.*' -or $f.Name -cnotmatch '^[a-zA-Z0-9._-]+\.dll$' -or
               !(Test-StudioStorageEntry $f)){continue}
            $f
        }
    }
}
function Test-StudioStorageIdle($Folder) {
    if([IO.File]::ReadAllText($pointer).Trim() -cne $active){throw 'The active version changed.'}
    $filter="Name='Xuji.Desktop.exe' OR Name='Xuji.Worker.exe' OR Name='Xuji.Mosaic.exe'"
    foreach($p in Get-CimInstance Win32_Process -Filter $filter){
        if(!$p.ExecutablePath -or $p.ExecutablePath.StartsWith($Folder.FullName+'\',[StringComparison]::OrdinalIgnoreCase)){
            return $false
        }
    }
    return $true
}
function Get-StudioStorageKey($Dir,$File) {
    $File.FullName.Substring($Dir.FullName.Length+1)
}
if(!(Test-StudioStorageEntry $root) -or !(Test-StudioStorageEntry (Get-Item -LiteralPath $pointer)) -or
    [IO.DriveInfo]::new($root.Root.FullName).DriveFormat -ne 'NTFS' -or !(Test-Path -LiteralPath $compact -PathType Leaf)){
    throw 'An ordinary local NTFS release folder with compact.exe is required.'
}
$active=[IO.File]::ReadAllText($pointer).Trim()
if($active -cnotmatch '^\d+\.\d+\.\d+$'){throw 'Invalid active release.'}
$source=Get-Item -LiteralPath (Join-Path $root.FullName "Creator-$active")
if(!(Test-StudioStoragePackage $source)){throw 'Bad active release identity.'}
$releases=@(Get-ChildItem -LiteralPath $root.FullName -Directory |
    Where-Object {$_.Name -cmatch '^Creator-\d+\.\d+\.\d+$'} |
    Sort-Object {[version]$_.Name.Substring(8)} -Descending)
$targets=@($releases|Select-Object -Skip $KeepNewest|Where-Object {
    [version]$_.Name.Substring(8) -lt [version]$active -and (!$Version -or $_.Name -ceq "Creator-$Version")
})
if(!$targets.Count){throw 'No eligible older release. Active and recent releases are always excluded.'}
$reference=@{}
if($Mode -ne 'Restore'){
    foreach($file in Get-StudioStorageRuntime $source){
        $reference[(Get-StudioStorageKey $source $file)]=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    if($reference.Count -eq 0){throw 'No trusted runtime files.'}
}
$gate=[Threading.Mutex]::new($false,'Local\Xuji-Studio-Release-Switch')
try{
    try{$locked=$gate.WaitOne(0)}catch [Threading.AbandonedMutexException]{$locked=$true}
    if(!$locked){throw 'A release switch is in progress.'}
    if($Mode -eq 'Compress' -and !(Test-Path -LiteralPath $registry)){[void][IO.Directory]::CreateDirectory($registry)}
    if((Test-Path -LiteralPath $registry) -and !(Test-StudioStorageEntry (Get-Item -LiteralPath $registry))){
        throw 'Refusing redirected storage journal.'
    }
    foreach($folder in $targets){
        if(!(Test-StudioStoragePackage $folder) -or !(Test-StudioStorageIdle $folder)){continue}
        $note=Join-Path $registry ($folder.Name+'.json')
        $saved=@{}
        if(Test-Path -LiteralPath $note){
            $n=Get-Item -LiteralPath $note
            if(!(Test-StudioStorageEntry $n) -or $n.Length -gt 1MB){throw 'Invalid runtime storage journal.'}
            $saved=[IO.File]::ReadAllText($note)|ConvertFrom-Json -AsHashtable
        }
        # The active package may have upgraded its runtime since compression.
        # Restore an unchanged file by its recorded digest, never a path from JSON.
        $expected=if($Mode -eq 'Restore'){$saved}else{$reference}
        $files=@(foreach($f in Get-StudioStorageRuntime $folder){
            $key=Get-StudioStorageKey $folder $f
            $packed=($f.Attributes -band $compressed) -ne 0
            if($packed -ne ($Mode -eq 'Restore') -or $expected[$key] -isnot [string] -or
                $expected[$key] -cnotmatch '^[A-F0-9]{64}$'){continue}
            if((Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash -cne $expected[$key]){continue}
            $f
        })
        if(!$files.Count){continue}
        if($Mode -ne 'Preview'){
            if($Mode -eq 'Compress'){
                foreach($f in $files){
                    $key=Get-StudioStorageKey $folder $f
                    $saved[$key]=$reference[$key]
                }
                $temp=Join-Path $registry ([Guid]::NewGuid().ToString('N')+'.tmp')
                [IO.File]::WriteAllText($temp,($saved|ConvertTo-Json -Compress))
                [IO.File]::Move($temp,$note,$true)
            }
            $flag=if($Mode -eq 'Restore'){'/U'}else{'/C'}
            for($offset=0;$offset -lt $files.Count;$offset+=30){
                $page=$files[$offset..([Math]::Min($files.Count-1,$offset+29))]
                $paths=@($page|ForEach-Object {$_.FullName})
                if(!($paths.Count -gt 0) -or ([string]::Join(' ', $paths)).Length -gt 29000){throw 'Unsafe command size.'}
                if(!(Test-StudioStorageIdle $folder)){throw 'Package became active during verification.'}
                foreach($path in $paths){
                    $before=Get-Item -LiteralPath $path
                    if(!(Test-StudioStorageEntry $before) -or
                       (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $expected[(Get-StudioStorageKey $folder $before)]){
                        throw "Runtime file changed before operation: $path"
                    }
                }
                & $compact $flag /Q @paths |Out-Null
                if($LASTEXITCODE -ne 0){throw "NTFS operation failed in $($folder.Name)."}
                foreach($path in $paths){
                    $check=Get-Item -LiteralPath $path
                    $key=Get-StudioStorageKey $folder $check
                    if(!(Test-StudioStorageEntry $check) -or
                        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $expected[$key] -or
                        (($check.Attributes -band $compressed) -ne 0) -ne ($Mode -eq 'Compress')){
                        throw "Runtime file verification failed for $path"
                    }
                }
            }
        }
        [pscustomobject]@{Package=$folder.Name;Action=$Mode;Count=$files.Count;Bytes=($files|Measure-Object Length -Sum).Sum}
    }
}finally{
    if($locked){$gate.ReleaseMutex()}
    $gate.Dispose()
}
