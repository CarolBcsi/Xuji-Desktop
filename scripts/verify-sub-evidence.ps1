#requires -Version 7.2
# Offline read-only comparison of a finished run; never invokes a test or the installer.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
    if([version]$Version -lt [version]'0.45.0'){throw 'No subscription in this release'}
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
        if($rows[0] -cne "Sub45 runtime: $runtime" -or $rows.Count -lt 2 -or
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
    foreach($name in '分集订阅.md','按季选源.md','离线实训.md','整周收件.md','观察日报.md','整周追番.md','按季工作台.md'){
        if((Get-FileHash -LiteralPath (LocalFile "docs/$name")).Hash -cne
            (Get-FileHash -LiteralPath (LocalFile "$release/$name")).Hash){throw "Guide mismatch: $name"}
    }
    "PASS 分集订阅 · seven guides match; MSI $Version SHA256 $hash"
    $pair=@(Log "version-pair-$Version")
    $markers=@($pair -cmatch '^MSI ')
    if($markers.Count -ne 1 -or $markers[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration" -or
       $pair[-1] -cnotlike 'NOT RUN: MSI registration*'){throw 'Wrong or incomplete version-pair run'}
    $source=foreach($suffix in '','-worker'){
        Run "$Version-verify-sub45$suffix" development
    }
    $packed=@($pair -cmatch '^PASS 分集(语法|保护|故障|收件|补全|镜像|恢复|联搜|后台) · ')
    Ordered $source $packed ([ordered]@{'分集语法'=12;'分集保护'=12;'分集故障'=8;'分集收件'=13;'分集补全'=9;'分集镜像'=8;'分集恢复'=8;'分集联搜'=8;'分集后台'=9})
    foreach($mode in 'ui','entry'){
        $a=@(Run "$Version-verify-sub45-$mode" development)
        $b=@(Run "packaged-sub-$mode-$Version" $Version)
        if($mode -eq 'ui'){Ordered $a $b ([ordered]@{'分集编辑 WPF'=20})}
        else{Ordered $a $b ([ordered]@{'分集入口 WPF'=17})}
    }
    'NOT RUN: MSI registration, real source requests, login, downloads or submission.'
}finally{Pop-Location}
