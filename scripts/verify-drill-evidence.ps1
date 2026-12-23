#requires -Version 7.2
# Compare the public-API checks from the development run with the same tests
# compiled against the extracted release. Never launch the installer or Worker.
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    function ReadPass([string]$name) {
        $file=Get-Item -LiteralPath "evidence/$name.txt"
        if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected a normal evidence file'}
        $lines=Get-Content -LiteralPath $file.FullName -Encoding utf8
        if($lines -match '^(Unhandled exception|FAIL |异常终止|Error:)'){throw "Non-passing evidence: $name"}
        $pass=@($lines | Where-Object {$_.StartsWith('PASS ')})
        if(!$pass.Length){throw "No checks: $name"}
        return $pass
    }
    function EqualSequence($expected,$actual,$name){
        if(!$expected.Length -or $expected.Length -ne $actual.Length){throw "Missing or unexpected checks: $name"}
        for($i=0;$i -lt $expected.Length;$i++){
            if($expected[$i] -cne $actual[$i]){throw "Different assertion $name at $i"}
        }
        "PASS $name identical ordered checks: $($expected.Length)"
    }
    $release="artifacts/setup-$Version"
    $msi=Get-FileHash -LiteralPath "$release/Xuji-Offline-$Version-x64.msi"
    if($msi.Hash -cne (Get-Content -LiteralPath "$release/SHA256.txt" -First 1)){throw 'Package digest mismatch'}
    $extracted=ReadPass "install-verify-$Version"
    $count=@(Import-Csv -LiteralPath "$release/payload.csv").Length
    if(!$count -or $extracted -cnotcontains "PASS $count extracted file hashes" -or
        $extracted -cnotcontains 'PASS Extracted Worker isolated process'){throw 'Incomplete package extraction'}
    "PASS $Version : $count files in extraction record, current MSI $($msi.Hash)"
    $pair=ReadPass "version-pair-$Version"
    $dev=ReadPass "$Version-verify-drill37-tests"
    $worker=ReadPass "$Version-verify-drill37-worker"
    # The harnesses schedule export and damage independently, preserve order within each.
    foreach($label in 'inventory: ','37 回执核对 ','隔离恢复 · ','隔离演练汇总 · ','恢复防损 · '){
        $pattern='^PASS '+[regex]::Escape($label)
        EqualSequence @($dev -cmatch $pattern) @($pair -cmatch $pattern) $label
    }
    EqualSequence $worker @($pair -cmatch '^PASS (多源半批恢复 · |后台异常恢复 · )') 'mirror-worker'
    EqualSequence @(ReadPass "$Version-verify-drill37-ui") @(ReadPass "packaged-drill-$Version") 'WPF'
    if($dev -cnotcontains 'PASS 隔离试升 开发版 · 仅隔离停机，不更改已有版本标记' -or
        $pair -cnotcontains "PASS 隔离试升 $Version · 仅试开分支写入新标记并额外停机一次" -or
        $pair -cnotcontains "PASS 隔离试升 $Version · 发行版预检即阻止高版库降级，未发布额外分支" -or
        $pair -cnotcontains 'PASS 恢复演练 · 两集多源与两份模拟受理均可回查，同版打开不升级'){
        throw 'Missing release-specific or development-only proof'
    }
    'PASS release marker, same-version replay and downgrade checks distinct from development'
    'NOT RUN by this comparison: registration, installation, live use, new workflow tests or formal acceptance.'
} finally {Pop-Location}
