#requires -Version 7.2
# Stage only the reviewed synthetic roster. No MSI registration or application launch.
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$Version,
      [switch]$Stage,[switch]$CheckRuns,[switch]$CheckDelivery)
if($CheckDelivery){$CheckRuns=$true}
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try {
    if([version]$Version -lt [version]'0.40.0'){throw 'Requires weekly roster build'}
    function Ordinary([string]$path,[bool]$directory=$false){
        $item=Get-Item -LiteralPath $path -Force
        # Reject reparse points, offline data, cloud recall flags and hard-linked files.
        if($item.PSIsContainer -ne $directory -or ([int]$item.Attributes -band 0x441400) -or $item.LinkType){
            throw "Expected ordinary local item: $path"
        }
        $item.FullName
    }
    $null=Ordinary 'artifacts' $true
    $null=Ordinary 'docs' $true
    $release=Ordinary "artifacts/setup-$Version" $true
    $hash=(Get-FileHash -LiteralPath (Ordinary "$release/Xuji-Offline-$Version-x64.msi") -Algorithm SHA256).Hash
    $expected=@(Get-Content -LiteralPath (Ordinary "$release/SHA256.txt") -Encoding ascii)
    if($expected.Count -ne 1 -or $expected[0] -cne $hash){throw 'MSI digest mismatch'}

    $names=@('README.md','calendar.json')
    foreach($id in '400001','400002'){
        $names+="$id.json","$id-fsdm-update.json"
        foreach($source in 'anich','fsdm','xfdmnext'){
            $names+="$id-$source-detail.json","$id-$source-search.json"
        }
    }
    function CheckTree([string]$folder){
        $null=Ordinary $folder $true
        $list=@(Get-ChildItem -LiteralPath $folder -Force)
        if($list.Count -ne 18){throw "Expected 17 JSON files and one README: $folder"}
        foreach($item in $list){
            if($item.Name -cnotin $names){throw "Unexpected fixture: $($item.Name)"}
            $null=Ordinary $item.FullName
            if($item.Length -le 0 -or $item.Length -gt 4MB){throw "Unexpected file size: $($item.Name)"}
        }
    }
    $fixtures=Ordinary 'docs/整周演练' $true
    CheckTree $fixtures
    $target=Join-Path $release '整周演练'
    $adding=$Stage -and !(Test-Path -LiteralPath $target)
    if($adding){
        $pending=Join-Path $release ('week-'+[guid]::NewGuid().ToString('N')+'.partial')
        $null=New-Item -ItemType Directory -Path $pending
        $null=Ordinary $pending $true
        foreach($name in $names){
            [IO.File]::Copy((Ordinary "$fixtures/$name"),(Join-Path $pending $name),$false)
        }
    }else{$pending=$target}
    CheckTree $pending
    foreach($name in $names){
        if((Get-FileHash -LiteralPath (Ordinary "$fixtures/$name")).Hash -cne
           (Get-FileHash -LiteralPath (Ordinary "$pending/$name")).Hash){throw "Fixture mismatch: $name"}
    }
    if($adding){[IO.Directory]::Move($pending,$target)}
    "PASS 整周演练 · 18 files match, no links or overwrite; MSI $Version SHA256 $hash"
    if(!$CheckRuns){return}

    $null=Ordinary 'evidence' $true
    function ReadChecks([string]$name,[string]$runtime){
        $lines=@(Get-Content -LiteralPath (Ordinary "evidence/$name.txt") -Encoding utf8)
        if(!$lines.Count -or $lines -match '^\s*(Unhandled exception|FAIL\b|异常终止|Error:|Exception:)'){
            throw "Empty or failed run: $name"
        }
        if($runtime -eq 'pair'){
            $marker=@($lines -cmatch '^MSI ')
            if($marker.Count -ne 1 -or $marker[0] -cne "MSI $Version · extracted binaries, isolated SQLite pair; no external requests or registration"){
                throw "Wrong extracted version: $name"
            }
            return $lines -cmatch '^PASS (周表匹配|整周名单|整周联搜|整周回滚|整周防护|整周改期|整周独立 Worker) · '
        }
        if($lines[0] -cne "Week40 runtime: $runtime" -or @($lines -cmatch '^Week40 runtime:').Count -ne 1){
            throw "Wrong runtime: $name"
        }
        $lines -cmatch '^PASS '
    }
    $counts=@{
        '周表匹配'=12;'整周名单'=14;'整周联搜'=10;'整周回滚'=9;'整周防护'=20;'整周改期'=9
        '整周独立 Worker'=11;'整周名单 WPF'=18;'整周联搜 WPF'=17
    }
    function CheckGroups([string[]]$lines,[string[]]$labels){
        $total=0
        foreach($label in $labels){
            $subset=@($lines -cmatch ('^PASS '+[regex]::Escape($label)+' · \S'))
            if($subset.Count -ne $counts[$label] -or @($subset|Sort-Object -Unique).Count -ne $subset.Count -or
               ($subset -join "`n") -cne ($lines[$total..($total+$subset.Count-1)] -join "`n")){
                throw "Missing, repeated or reordered assertions: $label ($($subset.Count))"
            }
            $total+=$subset.Count
        }
        if($total -ne $lines.Count){throw "Unexpected checks: $labels"}
    }
    function CompareRuns([string[]]$source,[string[]]$package,[string]$label){
        if(![System.Linq.Enumerable]::SequenceEqual($source,$package)){
            throw "Different or reordered assertions: $label"
        }
        "PASS $label · $($source.Count) identical ordered checks"
    }
    $core=@(ReadChecks "$Version-verify-week40" development)
    $worker=@(ReadChecks "$Version-verify-week40-worker" development)
    CheckGroups $core @('周表匹配','整周名单','整周联搜','整周回滚','整周防护','整周改期')
    CheckGroups $worker '整周独立 Worker'
    CompareRuns ($core+$worker) @(ReadChecks "version-pair-$Version" pair) '整周核心与独立后台'
    foreach($mode in 'ui','sweep'){
        $label=if($mode -eq 'ui'){'整周名单 WPF'}else{'整周联搜 WPF'}
        $dev=@(ReadChecks "$Version-verify-week40-$mode" development)
        CheckGroups $dev $label
        CompareRuns $dev @(ReadChecks "packaged-week-$mode-$Version" $Version) $label
    }
    if($CheckDelivery){
        if([version]$Version -lt [version]'0.40.1'){throw 'Requires intake layout guard'}
        $packed=@(Get-Content -LiteralPath (Ordinary "evidence/packaged-watch-$Version.txt") -Encoding utf8)
        $dev=@(Get-Content -LiteralPath (Ordinary "evidence/$Version-verify-watch-ui.txt") -Encoding utf8)
        if($packed.Count -ne 20 -or @($packed -cnotmatch '^PASS 追踪计划 WPF · \S').Count -or
           @($packed|Sort-Object -Unique).Count -ne 20 -or $packed[13] -cnotlike '*收件目录覆盖工作区*' -or
           $packed[14] -cnotlike '*尾段覆盖工作区*'){throw 'Incomplete intake window checks'}
        CompareRuns $dev $packed '按集追踪与收件路径 WPF'

        $loop=@(Get-Content -LiteralPath (Ordinary "evidence/season-loop-$Version.txt") -Encoding utf8)
        $expectedMarker="Season proof MSI $Version; generated local files and local archive only"
        if($loop.Count -lt 5 -or $loop[0] -cnotlike "PASS 整周演练 · * MSI $Version SHA256 $hash" -or
           $loop[3] -cne $expectedMarker -or $loop[-1] -cne 'NOT RUN: online downloads, account actions, registered installation and real archive acceptance.' -or
           @($loop[4..($loop.Count-2)] -cnotmatch '^PASS ').Count){throw 'Incomplete or wrong-version offline chain'}
        $groups=[ordered]@{'整周演练'=1;'联搜演练'=1;'六源联搜'=1;'同季联验'=6;'按季回执'=17;'按季恢复'=12;'按季单点故障'=5;'整周恢复'=11;'整周交接'=12}
        $all=@($loop -cmatch '^PASS ')
        foreach($g in $groups.Keys){
            $part=@($all -clike "PASS $g · *")
            if($part.Count -ne $groups[$g] -or @($part|Sort-Object -Unique).Count -ne $part.Count){
                throw "Incomplete or repeated offline chain checks: $g"
            }
        }
        $last=@($all -clike 'PASS 整周交接 · *')
        $labels=@('拒绝覆盖受管输出','拒绝库上层尾段','路径比较忽略大小写','旧登记冲突一次转待核实','共用投递目录','单个后台完成两部真实拼接','WeekA40 S1E3','WeekB40 S1E3','重开后两份成片仅一笔')
        for($n=0;$n -lt $labels.Count;$n++){
            if(!$last[$n+3].StartsWith("PASS 整周交接 · "+$labels[$n],[StringComparison]::Ordinal)){
                throw "Unexpected weekly handoff check at $n"
            }
        }
        if($all.Count -ne 66 -or $all[-1] -cne $last[-1]){throw 'Unexpected chain length or final result'}
        "PASS 交接核对 · 3 fixture, 40 season, 11 restore and 12 two-show checks; package hash matches"
    }
    'NOT RUN by this comparison: installation, online requests, account actions or formal acceptance.'
}finally{Pop-Location}
