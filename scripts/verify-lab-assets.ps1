#requires -Version 7.2
# Read only: inspect PE metadata and resource bytes, without loading or invoking Xuji code.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try {
    if([version]$Version -lt [version]'0.43.0'){throw 'Requires an offline lab release'}
    function Plain([string]$path,[bool]$folder=$false){
        $item=Get-Item -LiteralPath $path -Force
        if($item.PSIsContainer -ne $folder -or $item.LinkType -or ([int]$item.Attributes -band 0x441400)){
            throw "Not an ordinary local item: $path"
        }
        return $item.FullName
    }
    function Digest([string]$path){
        (Get-FileHash -LiteralPath (Plain $path) -Algorithm SHA256).Hash
    }
    foreach($dir in 'evidence','artifacts','docs','docs/整周演练','src','src/Xuji.Core','src/Xuji.Core/LabSamples'){
        $null=Plain $dir $true
    }
    $release=Plain "artifacts/setup-$Version" $true
    foreach($dir in '整周演练','批量镜像演练','批量镜像演练/合成样片'){$null=Plain "$release/$dir" $true}
    $msi=Digest "$release/Xuji-Offline-$Version-x64.msi"
    if((Get-Content -LiteralPath (Plain "$release/SHA256.txt") -Raw).Trim() -cne $msi){throw 'MSI hash mismatch'}
    $manifest=@(Import-Csv -LiteralPath (Plain "$release/payload.csv") -Encoding utf8)
    $log=@(Get-Content -LiteralPath (Plain "evidence/install-verify-$Version.txt") -Encoding utf8)
    $prefix='PASS Administrative extraction exit 0 in '
    $lines=@($log|Where-Object {$_.StartsWith($prefix,[StringComparison]::Ordinal)})
    if($lines.Count -ne 1 -or $log -cnotcontains 'PASS Extracted Worker isolated process' -or
       $log -cnotcontains "PASS $($manifest.Count) extracted file hashes"){throw 'Complete the isolated MSI audit first'}
    $audit=$lines[0].Substring($prefix.Length)
    $expected=[regex]::Escape((Join-Path $PWD.Path 'artifacts\msi-audit-'))
    if($audit -cnotmatch "\A$expected[0-9a-f]{32}\z"){throw 'Unexpected extraction path'}
    $null=Plain $audit $true
    $null=Plain "$audit/LocalApp" $true
    $image=Plain "$audit/LocalApp/XujiOffline" $true
    $null=Plain "$image/worker" $true
    $core=Plain "$image/Xuji.Core.dll"
    $hash=Digest $core
    foreach($name in 'Xuji.Core.dll','worker\Xuji.Core.dll'){
        $rows=@($manifest|Where-Object Path -eq $name)
        if($rows.Count -ne 1 -or $rows[0].Path -cne $name -or $rows[0].SHA256 -cne $hash -or
           (Digest "$image/$name") -cne $hash){throw "Extracted library mismatch: $name"}
    }
    "PASS 实训资源 · Desktop and Worker Core match manifest · $hash"

    $files=@{}
    function Expect([string]$name,[string]$source,[string]$kit){
        $sha=Digest "$source/$name"
        if((Digest "$release/$kit/$name") -cne $sha){throw "Staged sample mismatch: $name"}
        $files.Add("Xuji.Lab.$name",$sha)
    }
    $json=@('calendar.json')
    foreach($id in '400001','400002'){
        $json+="$id.json","$id-fsdm-update.json"
        foreach($source in 'anich','fsdm','xfdmnext'){$json+="$id-$source-detail.json","$id-$source-search.json"}
    }
    foreach($name in $json){Expect $name 'docs/整周演练' '整周演练'}
    foreach($name in '片尾.mp4','Batch36-S01E03-FSDM.mp4','Batch36-S01E05-AniCh.mp4'){
        Expect $name 'src/Xuji.Core/LabSamples' '批量镜像演练/合成样片'
    }

    # Both files have the same SHA256. Parse one resource section (little-endian length + embedded data).
    $stream=[IO.File]::OpenRead($core)
    try {
        $pe=[Reflection.PortableExecutable.PEReader]::new($stream)
        $sha=[Security.Cryptography.SHA256]::Create()
        try {
            $meta=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $directory=$pe.PEHeaders.CorHeader.ResourcesDirectory
            if($directory.Size -lt 4 -or $directory.Size -gt 16MB){throw 'Invalid resource directory size'}
            [byte[]]$bytes=$pe.GetSectionData($directory.RelativeVirtualAddress).GetContent(0,$directory.Size)
            $count=0
            foreach($handle in $meta.ManifestResources){
                $resource=$meta.GetManifestResource($handle)
                $name=$meta.GetString($resource.Name)
                if(!$name.StartsWith('Xuji.Lab.',[StringComparison]::OrdinalIgnoreCase)){continue}
                if(!$resource.Implementation.IsNil -or $files.Keys -cnotcontains $name){throw "External, unexpected or duplicate asset: $name"}
                $start=[int]$resource.Offset
                if($start -lt 0 -or $start -gt $bytes.Length-4){throw "Invalid asset offset: $name"}
                $size=[BitConverter]::ToInt32($bytes,$start)
                if($size -lt 1 -or $size -gt $bytes.Length-$start-4){throw "Invalid asset size: $name"}
                $actual=[Convert]::ToHexString($sha.ComputeHash($bytes,($start+4),$size))
                if($actual -cne $files[$name]){throw "Embedded asset mismatch: $name"}
                $files.Remove($name)
                $count++
            }
            if($count -ne 20 -or $files.Count){throw 'Incomplete embedded lab samples'}
        }finally{$sha.Dispose();$pe.Dispose()}
    }finally{$stream.Dispose()}
    "PASS 实训资源 · 17 JSON and 3 synthetic MP4s match embedded, source and staged SHA256"
    if((Digest 'docs/离线实训.md') -cne (Digest "$release/离线实训.md")){throw 'Guide mismatch'}
    "PASS 实训资源 · guide matches staged copy · MSI $Version SHA256 $msi"
    'NOT RUN: product launch, MSI registration, online requests or real accounts.'
}finally{Pop-Location}
