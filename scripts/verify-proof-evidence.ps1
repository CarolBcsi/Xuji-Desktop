#requires -Version 7.2
# Offline read-only comparison of a finished run; never invokes a test or the installer.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
    if([version]$Version -lt [version]'0.46.0'){throw 'No delivery proof in this release'}
    function LocalFile([string]$file){
        $entry=Get-Item -LiteralPath $file -Force
        if($entry.PSIsContainer -or !$entry.Length -or $entry.LinkType -or ([int]$entry.Attributes -band 0x441400)){
            throw "Not a regular local file: $file"
        }
        $entry.FullName
    }
    function Log([string]$name){
        $rows=@(Get-Content -Encoding utf8 -LiteralPath (LocalFile "evidence/$name.txt"))
        if(!$rows.Count -or $rows -match '^\s*(FAIL\b|Unhandled exception|Exception:|error \w+|异常终止)'){
            throw "Incomplete run: $name"
        }
        return $rows
    }
    function Run([string]$name,[string]$runtime){
        $rows=@(Log $name)
        if($rows[0] -cne "Proof46 runtime: $runtime" -or $rows.Count -lt 2 -or
            @($rows[1..($rows.Count-1)] -cnotmatch '^PASS ').Count){throw "Unexpected version or output: $name"}
        return $rows[1..($rows.Count-1)]
    }
    function Ordered([string[]]$source,[string[]]$package,[System.Collections.IDictionary]$expected){
        $position=0
        foreach($label in $expected.Keys){
            $lines=@($source -cmatch ('^PASS '+[regex]::Escape($label)+' · \S'))
            if($lines.Count -ne $expected[$label] -or @($lines|Sort-Object -Unique).Count -ne $lines.Count -or
                ($lines -join "`n") -cne ($source[$position..($position+$lines.Count-1)] -join "`n")){
                throw "Incomplete, duplicate or unordered checks: $label"
            }
            $position+=$lines.Count
        }
        if($position -ne $source.Count -or ![System.Linq.Enumerable]::SequenceEqual($source,$package)){
            throw 'Different development and extracted checks'
        }
        "PASS $($expected.Keys -join '、') · $position identical ordered checks"
    }
    $release="artifacts/setup-$Version"
    foreach($dir in 'artifacts','docs','evidence',$release){
        $entry=Get-Item -LiteralPath $dir -Force
        if(!$entry.PSIsContainer -or $entry.LinkType -or ([int]$entry.Attributes -band 0x441400)){throw "Unexpected directory: $dir"}
    }
    $hash=(Get-FileHash -LiteralPath (LocalFile "$release/Xuji-Offline-$Version-x64.msi")).Hash
    if((Get-Content -LiteralPath (LocalFile "$release/SHA256.txt") -Raw).Trim() -cne $hash){throw 'Digest mismatch'}
    foreach($name in '交付核验.md','分集订阅.md','按季选源.md','离线实训.md','整周收件.md','观察日报.md','整周追番.md','按季工作台.md'){
        if((Get-FileHash -LiteralPath (LocalFile "docs/$name")).Hash -cne
            (Get-FileHash -LiteralPath (LocalFile "$release/$name")).Hash){throw "Guide mismatch: $name"}
    }
    "PASS 交付核验 · eight guides match; MSI $Version SHA256 $hash"
    $pair=@(Log "version-pair-$Version")
    $markers=@($pair -cmatch '^MSI ')
    if($markers.Count -ne 1 -or $markers[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration" -or
       $pair[-1] -cnotlike 'NOT RUN: MSI registration*'){throw 'Wrong or incomplete version-pair run'}
    $source=@(Run "$Version-verify-proof46" development)
    $packed=@($pair -cmatch '^PASS 交付(实核|保护|导出|平台|长路径|分块|回执|媒体) · ')
    Ordered $source $packed ([ordered]@{'交付实核'=9;'交付保护'=11;'交付导出'=11;'交付平台'=10;'交付长路径'=5;'交付分块'=13;'交付回执'=10;'交付媒体'=10})
    foreach($mode in 'ui','entry'){
        $a=@(Run "$Version-verify-proof46-$mode" development)
        $b=@(Run "packaged-proof-$mode-$Version" $Version)
        if($mode -eq 'ui'){Ordered $a $b ([ordered]@{'交付核验 WPF'=16})}
        else{Ordered $a $b ([ordered]@{'交付入口 WPF'=16})}
    }
    'NOT RUN: MSI registration, real source requests, login, downloads or submission.'
}finally{Pop-Location}
