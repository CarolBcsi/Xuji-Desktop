#requires -Version 7.2
# Compare captured assertions only. Do not launch the MSI, application or worker.
param([Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try {
    if([version]$Version -lt [version]'0.39.0'){throw 'Season desk requires 0.39.0 or later'}
    function Ordinary([string]$path,[bool]$directory=$false){
        $item=Get-Item -LiteralPath $path
        if($item.PSIsContainer -ne $directory -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint){
            throw "Expected unlinked evidence: $path"
        }
        $item.FullName
    }
    function Log([string]$name,[string]$marker='',[string]$expected=''){
        $lines=@(Get-Content -LiteralPath (Ordinary "evidence/$name.txt") -Encoding utf8)
        if(!$lines.Count -or $lines -match '^\s*(Unhandled exception|FAIL\b|异常终止|Error:|Exception:)'){
            throw "Empty or failed run: $name"
        }
        if($marker){
            $tag=@($lines -cmatch $marker)
            if($tag.Count -ne 1 -or $tag[0] -cne $expected){throw "Wrong or missing runtime: $name"}
        }
        $lines -cmatch '^PASS '
    }
    function DeskRun([string]$name,[string]$runtime){
        Log $name '^Desk39 runtime:' "Desk39 runtime: $runtime"
    }
    # Freeze the reviewed 39 suite independently of both runs. Values are SHA256
    # of UTF-8 ordered PASS lines for each label, LF between lines, no trailing LF.
    # A truncated or edited pair of identical logs must not pass comparison.
    $checks=[ordered]@{
        '分集履历'       = 9,'AE74B06FC6A34AD5F7D8B9539141BA0BB22DDBF9EF3896E855B2787D5FE9A780'
        '工作台预览'     =15,'EA2ADD866C2BBD575BEFE339C4B5B9F3AEAA0BBED28CB865BD3678D0A909793D'
        '按季批选'       =12,'ABDFE6023F6998D8EBD8437297922F27F77D923520EE820CA4929CD9E9DD497A'
        '工作台导出'     = 8,'F79CF69A96FD28A50D61441F8430FABFCD8F6F0C697013F3C54EA019631E6F38'
        '按季档案'       = 9,'724830CEAA51B64525EC090360FD66A18E78C93BDABEFC46527177F78644A1F9'
        '按季等待'       = 9,'EFC8BA0362A5FC0873FA825D555B28C6F52A996CD4AC0955D06E9FC2E98988A1'
        '按季实片'       =15,'8380C0A31D5071F2430336865D6447321077DA643A78DC3FF39A43CBFE37D362'
        '按季工作台 WPF' =16,'054AE97239B1ABD8D62E944A90E052591C2F5F4F02CA59FD18F618D2E6C7B629'
        '按季预览 WPF'   =15,'6700E29872507B81D0E94EEC4BADD723894A29AC3426AFBBE65DD1FBB26F681F'
        '按季入口'       = 2,'81704C92682D61E3DAF17429B9E2953F6516806D36052D8319026BDEF9E187E6'
    }
    function ValidateGroups([string[]]$lines,[string[]]$groups){
        $start=0
        foreach($key in $groups){
            $n,$digest=$checks[$key]
            $rows=@($lines -cmatch ('^PASS '+[regex]::Escape($key)+' · '))
            if($rows.Count -ne $n -or @($rows|Sort-Object -Unique).Count -ne $n -or
               ($rows -join "`n") -cne ($lines[$start..($start+$n-1)] -join "`n")){
                throw "Missing, repeated or reordered checks: $key"
            }
            $bytes=[Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))
            $actual=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
            if($actual -cne $digest){throw "Assertion text changed: $key ($actual)"}
            $start+=$n
        }
        if($start -ne $lines.Count){throw "Unexpected extra assertions: $groups"}
    }
    function CompareRuns([string[]]$source,[string[]]$package,[string[]]$groups){
        ValidateGroups $source $groups
        if(($source -join "`n") -cne ($package -join "`n")){throw "Extracted checks differ: $groups"}
        "PASS $($groups -join '、') · $($source.Count) identical ordered checks"
    }
    $null=Ordinary 'artifacts' $true
    $null=Ordinary 'evidence' $true
    $release=Ordinary "artifacts/setup-$Version" $true
    $hash=(Get-FileHash -LiteralPath (Ordinary "$release/Xuji-Offline-$Version-x64.msi") -Algorithm SHA256).Hash
    if($hash -cne (Get-Content -LiteralPath (Ordinary "$release/SHA256.txt"))){throw 'MSI digest mismatch'}
    $count=@(Import-Csv -LiteralPath (Ordinary "$release/payload.csv")).Count
    $extraction=@(Log "install-verify-$Version")
    if(!$count -or $extraction -cnotcontains "PASS $count extracted file hashes" -or
       $extraction -cnotcontains 'PASS Extracted Worker isolated process'){throw 'Missing verified administrative extraction'}
    "PASS MSI $Version SHA256 $hash · $count files in extraction record"
    $pair=@(Log "version-pair-$Version" '^MSI ' "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration")
    $source=@(DeskRun "$Version-verify-desk39" development)
    $worker=@(DeskRun "$Version-verify-desk39-worker" development)
    ValidateGroups $worker '按季实片'
    $selected=@($pair -cmatch '^PASS (分集履历|工作台预览|按季批选|工作台导出|按季档案|按季等待|按季实片) · ')
    CompareRuns ($source+$worker) $selected @('分集履历','工作台预览','按季批选','工作台导出','按季档案','按季等待','按季实片')
    foreach($mode in 'ui','play'){
        $key=if($mode -eq 'ui'){'按季工作台 WPF'}else{'按季预览 WPF'}
        CompareRuns @(DeskRun "$Version-verify-desk39-$mode" development) @(DeskRun "packaged-desk-$mode-$Version" $Version) $key
    }
    $window=@(Log "ui41-$Version" '^PASS MSI ' "PASS MSI $Version isolated test desktop and database")
    ValidateGroups @($window -cmatch '^PASS 按季入口 · ') '按季入口'
    'PASS 按季入口 · 2 private-desktop checks in extracted version'
    'NOT RUN by this comparison: installation, online business, live accounts, or formal acceptance.'
}finally{Pop-Location}
