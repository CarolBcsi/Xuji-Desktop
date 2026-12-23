#requires -Version 7.2
# Review only the dedicated VM's evidence; never install, register or start any product.
[CmdletBinding(DefaultParameterSetName='dry')]
param([Parameter(Mandatory,ParameterSetName='real')][string]$Evidence,
      [Parameter(ParameterSetName='dry')][switch]$SelfTest)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$old='36FF3D767307934D81D71F9C69DCE4EB150E31285501D4614BC027972B3FE65F'
$new='0315C37D62587B5DCA23BBC4D87780E5EDF482A9E3C0C40C9861B5A67CF48220'
$first='{15869FBB-9EFB-44F0-99BC-865DCE177147}'
$second='{FA032E14-F91C-4E7E-B8EB-B4D8C683735C}'
$order='INSTALL','UPGRADE','UNINSTALL','REINSTALL','REMOVEAGAIN'
function Require([bool]$ok,[string]$message){if(!$ok){throw $message}}
function ValidateStages($set,[string]$run){
    Require ($run -cmatch '^[a-f0-9]{32}$' -and $set.Count -eq 5) 'Incomplete run'
    $seen=@{}
    for($i=0;$i -lt 5;$i++){
        $r=$set[$i]
        Require ($r.Run -ceq $run -and $r.Stage -ceq $order[$i]) 'Mixed runs or wrong stage'
        Require ($r.Exit -is [long] -and $r.Exit -eq 0 -and $r.Payload -is [long] -and $r.Payload -eq 663) 'Exit code or payload count mismatch'
        Require ($r.Log -cmatch '^[0-9A-F]{64}$' -and !$seen.ContainsKey($r.Log)) 'Repeated or missing log'
        $seen[$r.Log]=$true
        Require ($r.Registered -is [bool] -and $r.Registered -eq ($i -in 0,1,3)) 'Wrong registration outcome'
        $expected=if(!$i){'absent'}elseif($i -eq 1){'before-upgrade'}else{'before-uninstall'}
        Require ($r.Profile -ceq $expected) 'Wrong profile comparison'
        if(!$i){Require ($r.Product -ceq $first -and $r.Version -ceq '0.43.0' -and $r.Package -ceq $old) 'Old package mismatch'}
        else{Require ($r.Product -ceq $second -and $r.Version -ceq '0.44.0' -and $r.Package -ceq $new) 'New package mismatch'}
    }
}
function CompareSets($x,$y){
    Require ($x.Count -eq $y.Count -and $x.Contains('offline.db')) 'Incomplete tree'
    foreach($name in $x.Keys){
        Require ($y.Contains($name) -and $x[$name] -cmatch '^[0-9A-F]{64}$' -and $x[$name] -ceq $y[$name]) 'Profile digest mismatch'
    }
}
if($PSCmdlet.ParameterSetName -eq 'dry'){
    if(!$SelfTest){'Read-only review requires -Evidence or -SelfTest. No changes.';return}
    $key='0'*32
    # In-memory schema fixtures, never persisted or represented as installation records.
    $fixture=foreach($i in 0..4){
        [ordered]@{
            Run=$key;Stage=$order[$i];Exit=[long]0;Payload=[long]663;Log=([string]$i)*64
            Registered=($i -in 0,1,3)
            Profile=@('absent','before-upgrade','before-uninstall','before-uninstall','before-uninstall')[$i]
            Version=@('0.43.0','0.44.0')[[int]($i -gt 0)]
            Package=@($old,$new)[[int]($i -gt 0)]
            Product=@($first,$second)[[int]($i -gt 0)]
        }
    }
    $set=@($fixture|ConvertTo-Json|ConvertFrom-Json)
    ValidateStages $set $key
    $x=@{'offline.db'='A'*64;'offline.db-wal'='B'*64}
    CompareSets $x $x
    function Reject([string]$reason,[scriptblock]$act){
        $blocked=$false;try{& $act}catch{$blocked=$true}
        Require $blocked "Failed to reject $reason"
        "PASS schema only · rejected $reason"
    }
    Reject 'missing final removal' {ValidateStages $set[0..3] $key}
    foreach($bad in @{'Run'='1'*32;'Stage'='REINSTALL';'Exit'=[long]3010;'Registered'=$true;'Payload'=[long]662;'Package'=$old;'Product'=$first;'Version'='0.43.0';'Log'=$set[0].Log;'Profile'='absent'}.GetEnumerator()){
        $copy=@($fixture|ConvertTo-Json|ConvertFrom-Json)
        $copy[2].($bad.Key)=$bad.Value
        Reject $bad.Key {ValidateStages $copy $key}
    }
    Reject 'missing WAL' {CompareSets $x @{'offline.db'='A'*64}}
    Reject 'changed profile' {CompareSets $x @{'offline.db'='C'*64;'offline.db-wal'='B'*64}}
    'NOT RUN: registered operations or real evidence review.'
    return
}
function Plain([string]$path,[bool]$folder){
    $item=Get-Item -Force -LiteralPath $path
    Require ($item.PSIsContainer -eq $folder -and !$item.LinkType -and !([int]$item.Attributes -band 0x441400)) 'Expected regular local entry'
    return $item
}
Require ($Evidence -cmatch '^[a-zA-Z]:\\' -and [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Evidence)).DriveType -eq 'Fixed') 'Use a fixed local volume'
$base=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Evidence))
$key=[IO.Path]::GetFileName($base)
$homeDir=[Environment]::GetFolderPath('LocalApplicationData')
Require ($key -cmatch '^[0-9a-f]{32}$' -and [IO.Path]::GetDirectoryName($base) -ieq (Join-Path $homeDir 'XujiMsiTestLogs')) 'Use the original dedicated test log folder'
for($p=$base;$p;$p=[IO.Path]::GetDirectoryName($p)){$null=Plain $p $true}
$items=foreach($stage in $order){
    $log=Plain "$base/$stage.log" $false
    $receipt=Plain "$base/$stage.stage.json" $false
    Require ($log.Length -gt 0 -and $receipt.Length -lt 8192) 'Missing log or oversized stage receipt'
    $r=Get-Content -Raw -LiteralPath $receipt.FullName|ConvertFrom-Json
    Require ($r.Log -ceq (Get-FileHash -LiteralPath $log.FullName).Hash) 'Log digest mismatch'
    $r
}
ValidateStages $items $key
function Tree([string]$phase){
    $index=Plain "$base/$phase.json" $false
    Require ($index.Length -lt 16MB) 'Excessive number of test files'
    $ref=Get-Content -LiteralPath $index.FullName -Raw|ConvertFrom-Json -AsHashtable
    $pending=[Collections.Generic.Stack[string]]::new()
    $folder=(Plain "$base/$phase" $true).FullName
    $pending.Push($folder)
    $found=@{}
    while($pending.Count){
        foreach($item in Get-ChildItem -LiteralPath $pending.Pop() -Force){
            $null=Plain $item.FullName $item.PSIsContainer
            if($item.PSIsContainer){$pending.Push($item.FullName);continue}
            $name=[IO.Path]::GetRelativePath($folder,$item.FullName)
            Require (!$found.Contains($name)) 'Duplicate profile entry'
            $found.Add($name,(Get-FileHash -LiteralPath $item.FullName).Hash)
        }
    }
    # Traverse the observed tree, never paths from the index.
    CompareSets $found $ref
    return $found
}
$before=Tree 'before-upgrade'
$uninstall=Tree 'before-uninstall'
$reinstalled=Tree 'after-reinstall'
CompareSets $uninstall $reinstalled
"PASS five stage records and logs match; profile file counts $($before.Count), $($uninstall.Count), $($reinstalled.Count)."
'Not a signature or formal acceptance. Verify isolated host, operator log, offline launch, retained settings and rollback separately.'
