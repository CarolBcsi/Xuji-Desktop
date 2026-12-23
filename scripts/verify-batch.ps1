#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateRange(1,99999)][int]$Round,[switch]$SelfTest)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($Round -ge 41){
 & (Join-Path $PSScriptRoot 'verify-progress.ps1') -Round $Round -SelfTest:$SelfTest
 return
}
Push-Location (Split-Path $PSScriptRoot)
try{
 $known=@((Import-Csv docs/子任务总表.csv).编号)
 $path="docs/第$($Round)轮并行任务单.csv"
 $rows=@(Import-Csv -LiteralPath $path)
 function Require($ok,$why){if(!$ok){throw "BLOCK: $why"}}
 function CheckBatch($list){
    $done=@($list|Where-Object 状态 -eq '离线通过')
    Require ($done.Count -ge 15) 'fewer than 15 verified deliverables'
    $agents=@($done.负责人|Where-Object {$_ -cmatch '^/root/[a-z0-9_]+$'}|Sort-Object -Unique)
    Require ($agents.Count -ge 2 -and $done.负责人 -contains '/root') 'parallel ownership missing'
    foreach($column in '编号','交付结果','验收条件','证据','原始断言'){
        $distinct=@($done|ForEach-Object {($_.$column -replace '\s','').Trim()}|Sort-Object -Unique)
        Require ($distinct.Count -eq $done.Count -and $distinct -notcontains '') "duplicate or missing $column"
    }
    $logs=@{}
    foreach($row in $done){
        Require ($row.编号 -match "^$Round-\d{2,3}$" -and $row.台账 -in $known) "unknown task $($row.编号)"
        Require ($row.负责人 -in ($agents+@('/root'))) 'missing owner'
        Require ($row.交付结果.Length -ge 6 -and $row.验收条件.Length -ge 6) 'missing outcome'
        foreach($file in @($row.实现文件,$row.调用入口)){
            Require ($file -cmatch '^src/Xuji\.(Core|Desktop|Worker)/[a-zA-Z0-9_.-]+\.(cs|xaml)$' -and
                (Test-Path -LiteralPath $file -PathType Leaf)) "missing production path $file"
        }
        Require ($row.证据 -cmatch '^(evidence/[A-Za-z0-9_.-]+\.txt):([1-9]\d*)$') 'evidence must have a line'
        $log=$Matches[1];$line=[int]$Matches[2]
        if(!$logs.ContainsKey($log)){$logs[$log]=@(Get-Content -LiteralPath $log -Encoding utf8)}
        Require ($line -le $logs[$log].Count -and $row.原始断言.StartsWith('PASS ') -and
          $logs[$log][$line-1] -ceq $row.原始断言) "evidence mismatch $($row.编号)"
    }
    Write-Output "PASS round $Round : $($done.Count) deliverables, $($agents.Count) subagents + main; scope and outcomes require human review"
 }
 CheckBatch $rows
 if($SelfTest){
    function Reject($case,$items){
        try{CheckBatch $items |Out-Null}catch{if($_.Exception.Message.StartsWith('BLOCK:')){"PASS gate rejects $case";return};throw}
        throw "Gate accepted $case"
    }
    Reject '14 tasks' @($rows|Select-Object -First 14)
    $bad=@(Import-Csv $path);$bad|ForEach-Object {$_.负责人='/root'};Reject 'main alone' $bad
    $bad=@(Import-Csv $path);$bad[0].交付结果=$bad[1].交付结果;Reject 'duplicate result' $bad
    $bad=@(Import-Csv $path);$bad[0].证据=$bad[1].证据;Reject 'reused evidence' $bad
    $bad=@(Import-Csv $path);$bad[0].原始断言+=' changed';Reject 'fabricated assertion' $bad
    $bad=@(Import-Csv $path);$bad[0].调用入口='tests/Xuji.Tests/Program.cs';Reject 'test only' $bad
 }
}finally{Pop-Location}
