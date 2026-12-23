#requires -Version 7.2
# Offline read-only comparison of a finished run; never invokes a test or the installer.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
    if([version]$Version -lt [version]'0.43.0'){throw 'No lab in this release'}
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
        if($rows[0] -cne "Lab43 runtime: $runtime" -or $rows.Count -lt 2 -or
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
    foreach($name in '离线实训.md','整周收件.md','观察日报.md','整周追番.md','按季工作台.md'){
        if((Get-FileHash -LiteralPath (LocalFile "docs/$name")).Hash -cne
            (Get-FileHash -LiteralPath (LocalFile "$release/$name")).Hash){throw "Guide mismatch: $name"}
    }
    "PASS 离线实训 · five guides match; MSI $Version SHA256 $hash"
    $pair=@(Log "version-pair-$Version")
    $markers=@($pair -cmatch '^MSI ')
    if($markers.Count -ne 1 -or $markers[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration" -or
       $pair[-1] -cnotlike 'NOT RUN: MSI registration*'){throw 'Wrong or incomplete version-pair run'}
    $source=foreach($suffix in '','-exit','-cancel','-guard','-flow','-restore'){
        Run "$Version-verify-lab43$suffix" development
    }
    $packed=@($pair -cmatch '^PASS 实训(素材|导出|退出|取消|保护|流程|还原) · ')
    Ordered $source $packed ([ordered]@{'实训素材'=11;'实训导出'=14;'实训退出'=7;'实训取消'=8;'实训保护'=9;'实训流程'=17;'实训还原'=8})
    foreach($mode in 'ui','ui-run','ui-cancel'){
        $a=@(Run "$Version-verify-lab43-$mode" development)
        $b=@(Run "packaged-lab-$mode-$Version" $Version)
        if($mode -eq 'ui'){Ordered $a $b ([ordered]@{'实训入口 WPF'=17})}
        elseif($mode -eq 'ui-run'){Ordered $a $b ([ordered]@{'实训完成 WPF'=11})}
        else{Ordered $a $b ([ordered]@{'实训取消 WPF'=10})}
    }
    foreach($log in "$Version-verify-ui","packaged-ui-$Version"){
        $buttons=@((Log $log) -cmatch '^PASS (enabled 离线实训…|实训快捷入口 · )')
        if($buttons.Count -ne 2 -or $buttons[0] -cne 'PASS enabled 离线实训…' -or
          $buttons[1] -cne 'PASS 实训快捷入口 · 与模拟队列分开，关闭后保留停机代次'){throw "Lab overview entry unavailable: $log"}
    }
    'PASS 总览 · distinct from simulated queue, both builds preserve stopped state'
    ./scripts/verify-lab-assets.ps1 -Version $Version
    'NOT RUN: MSI registration, real source requests, login, downloads or submission.'
}finally{Pop-Location}
