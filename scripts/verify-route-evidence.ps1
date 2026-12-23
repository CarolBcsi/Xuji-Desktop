#requires -Version 7.2
# Offline read-only comparison of a finished run; never invokes a test or the installer.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
    if([version]$Version -lt [version]'0.44.0'){throw 'No season order in this release'}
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
        if($rows[0] -cne "Route44 runtime: $runtime" -or $rows.Count -lt 2 -or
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
    foreach($name in '按季选源.md','离线实训.md','整周收件.md','观察日报.md','整周追番.md','按季工作台.md'){
        if((Get-FileHash -LiteralPath (LocalFile "docs/$name")).Hash -cne
            (Get-FileHash -LiteralPath (LocalFile "$release/$name")).Hash){throw "Guide mismatch: $name"}
    }
    "PASS 逐集选源 · six guides match; MSI $Version SHA256 $hash"
    $pair=@(Log "version-pair-$Version")
    $markers=@($pair -cmatch '^MSI ')
    if($markers.Count -ne 1 -or $markers[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration" -or
       $pair[-1] -cnotlike 'NOT RUN: MSI registration*'){throw 'Wrong or incomplete version-pair run'}
    $source=foreach($suffix in '','-worker'){
        Run "$Version-verify-route44$suffix" development
    }
    $packed=@($pair -cmatch '^PASS 选源(导出|保护|故障|联搜|还原|镜像|时效|后台) · ')
    Ordered $source $packed ([ordered]@{'选源导出'=11;'选源保护'=16;'选源故障'=7;'选源联搜'=10;'选源还原'=7;'选源镜像'=9;'选源时效'=12;'选源后台'=7})
    foreach($mode in 'ui','order'){
        $a=@(Run "$Version-verify-route44-$mode" development)
        $b=@(Run "packaged-route-$mode-$Version" $Version)
        if($mode -eq 'ui'){Ordered $a $b ([ordered]@{'逐集选源 WPF'=18})}
        else{Ordered $a $b ([ordered]@{'本季顺序 WPF'=16})}
    }
    'NOT RUN: MSI registration, real source requests, login, downloads or submission.'
}finally{Pop-Location}
