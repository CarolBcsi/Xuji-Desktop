#requires -Version 7.2
# Offline read-only comparison of a finished run; never invokes a test or the installer.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
    if([version]$Version -lt [version]'0.42.0'){throw 'No week inbox in this release'}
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
        if($rows[0] -cne "Receive42 runtime: $runtime" -or $rows.Count -lt 2 -or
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
    foreach($name in '整周收件.md','观察日报.md','整周追番.md','按季工作台.md'){
        if((Get-FileHash -LiteralPath (LocalFile "docs/$name")).Hash -cne
            (Get-FileHash -LiteralPath (LocalFile "$release/$name")).Hash){throw "Guide mismatch: $name"}
    }
    "PASS 整周收件 · four guides match; MSI $Version SHA256 $hash"
    $pair=@(Log "version-pair-$Version")
    $markers=@($pair -cmatch '^MSI ')
    if($markers.Count -ne 1 -or $markers[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration" -or
       $pair[-1] -cnotlike 'NOT RUN: MSI registration*'){throw 'Wrong or incomplete version-pair run'}
    $core=@(Run "$Version-verify-receive42" development)
    $worker=@(Run "$Version-verify-receive42-worker" development)
    $business=@($pair -cmatch '^PASS (周收件|周收件防护|周收件回滚|周投递清单|周收件恢复|周分批交接|周收件去重|周收件后台) · ')
    Ordered ($core+$worker) $business ([ordered]@{'周收件'=9;'周收件防护'=21;'周收件回滚'=8;'周投递清单'=11;'周收件恢复'=9;'周分批交接'=4;'周收件去重'=9;'周收件后台'=10})
    foreach($mode in 'ui','enroll','history'){
        $a=@(Run "$Version-verify-receive42-$mode" development)
        $b=@(Run "packaged-receive-$mode-$Version" $Version)
        if($mode -eq 'ui'){Ordered $a $b ([ordered]@{'周收件 WPF'=22})}
        elseif($mode -eq 'enroll'){Ordered $a $b ([ordered]@{'周登记 WPF'=12})}
        else{Ordered $a $b ([ordered]@{'周批次 WPF'=12})}
    }
    $upgrade=@(Log ("receive-upgrade"+($Version -replace '^0\.|\.','')))
    foreach($p in @('0.41.0 prepare',$("$Version upgrade"),'0.41.0 restore')){
        $matches=@($upgrade -clike "PASS 收件试升 $p · *")
        $count=if($p.EndsWith('prepare')){2}elseif($p.EndsWith('upgrade')){7}else{4}
        if($matches.Count -ne $count -or @($matches|Sort-Object -Unique).Count -ne $count){throw "Upgrade checks: $p"}
    }
    if($upgrade[-1] -cnotlike 'NOT RUN: Windows registration*'){throw 'Incomplete rehearsal'}
    "PASS 收件试升 · old wait expired, new batch isolated, old version on independent copy only"
    'NOT RUN: registration, authorized upstream responses, live collection, user login or submission.'
}finally{Pop-Location}
