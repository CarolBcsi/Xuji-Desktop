#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateRange(41,99999)][int]$Round,[switch]$StatusOnly,[switch]$SelfTest,[switch]$Seal)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try {
 function Require($ok,[string]$why){if(!$ok){throw "BLOCK: $why"}}
 function Index($rows,$reference){
    $map=@{}
    foreach($r in $rows){
        $id=$r.编号
        Require ($id -cmatch '^\d\d-\d\d\.\d\d$' -and !$map.ContainsKey($id)) "原编号重复或异常 $id"
        if($null -ne $reference){
            Require $reference.ContainsKey($id) "不在原 116 项中 $id"
            foreach($field in '子任务','类别','验收证据要求'){
                Require ($r.$field -ceq $reference[$id].$field) "验收口径变化 $id $field"
            }
        }
        $map.Add($id,$r)
    }
    return $map
 }
 function IsDone($row){
    if($row.状态 -cin '待补齐','待实测','待确认'){return $false}
    Require ($row.状态 -cin '离线子项通过','正式验收通过') "未知验收状态 $($row.编号)"
    return $true
 }
 function Threshold([int]$start,[int]$end){
    Require ($start -ge 0 -and $start -lt 116 -and $end -ge 0 -and $end -le 116) '台账总数异常或已结束'
    return [Math]::Min(15,116-$start)
 }
 function Progress($start,$end){
    $need=Threshold $start $end
    Require ($end-$start -ge $need) "正式净增 $($end-$start)/$need；本轮未结，继续本轮，禁止重置基线"
 }
 function Proof($key,$item,$fresh,$record,$seen){
    Require ($item.结论 -ceq '通过' -and $fresh.本轮证据 -and $fresh.本轮证据 -cne $record.本轮证据) "未登记新证据 $key"
    Require ($item.证据 -cmatch '^evidence/[a-zA-Z0-9_.-]+\.txt:[1-9]\d*$') "证据路径错误 $key"
    $file,$number=$item.证据.Split(':')
    $number=[int]$number
    Require (!$seen.ContainsKey($item.证据) -and $fresh.本轮证据.Contains($item.证据)) "重复或未关联证据 $key"
    $seen[$item.证据]=$true
    $info=Get-Item -LiteralPath $file
    Require (!$info.LinkType) "不使用链接日志 $file"
    $lines=@(Get-Content -LiteralPath $file -Encoding utf8 -TotalCount $number)
    Require ($lines.Count -eq $number -and $lines[-1] -ceq $item.原始断言 -and $item.原始断言.StartsWith("PASS $key ")) "原始日志不符 $key"
    Require ($fresh.状态 -ceq '正式验收通过' -or $fresh.类别 -ceq '离线工程') "独立环境、人工、平台、长稳不能用离线通过抵扣 $key"
 }
 function Reject($label,[scriptblock]$case){
    try{& $case |Out-Null}catch{if($_.Exception.Message.StartsWith('BLOCK:')){Write-Output "PASS 拒绝 $label";return};throw}
    throw "错误放行 $label"
 }
 $basis='docs/子任务基线-0.20.1.csv'
 Require ((Get-FileHash $basis).Hash -eq '3DC506C586FA4BD5294B8D9E9372298E0FBABD01F198DEE9873AB015B73E9A6A') '原116项定义改变'
 $ref=Index (Import-Csv $basis) $null
 $pin='02E0D4F80CAB2D3389137B7EC701454C2D18DB1FC363E20C97391AE14BA16A0F'
 for($i=41;$i -le $Round;$i++){
    $frozen="docs/第$($i)轮验收基线.csv"
    Require ((Get-FileHash $frozen).Hash -eq $pin) "第 $i 轮基线被重置"
    if($i -lt $Round){
        $last=Get-Content "evidence/progress-$i.seal.json" -Raw|ConvertFrom-Json
        Require ($last.Round -eq $i -and $last.Before -ceq $pin) '基线链断开'
        Require ((Get-FileHash "docs/第$($i)轮正式验收任务单.csv").Hash -ceq $last.Sheet) '已封账任务单变化'
        Progress $last.Start $last.End
        $pin=$last.After
    }
 }
 $start=Index (Import-Csv $frozen) $ref
 $table='docs/子任务总表.csv'
 $sheet="docs/第$($Round)轮正式验收任务单.csv"
 $inputHashes=@{}
 foreach($file in $sheet,$table,'docs/剩余子任务.csv',$frozen){$inputHashes[$file]=(Get-FileHash -LiteralPath $file).Hash}
 $end=Index (Import-Csv $table) $ref
 $left=Index (Import-Csv 'docs/剩余子任务.csv') $ref
 $plan=Index (Import-Csv $sheet) $ref
 Require ($ref.Count -eq 116 -and $start.Count -eq 116 -and $end.Count -eq 116) '必须保留原116个编号'
 $owners=@($plan.Values.负责人|Sort-Object -Unique)
 if($plan.Count -lt 4){
    # When fewer than four IDs remain the extra agents perform independent reviews, not extra tasks.
    $reviews=@(Import-Csv "docs/第$($Round)轮交叉复核.csv")
    foreach($review in $reviews){
        Require ($plan.ContainsKey($review.编号) -and $review.负责人 -cmatch '^/root/[a-z0-9_]+$' -and $review.复核记录) '收尾需独立复核'
    }
    $owners=@(($owners+$reviews.负责人)|Sort-Object -Unique)
 }
 Require ($owners -contains '/root' -and @($owners|Where-Object {$_ -cmatch '^/root/[a-z0-9_]+$'}).Count -ge 3) '需主线及三个子代理'
 $startCount=0;$endCount=0;$gain=@();$lost=@();$seen=@{}
 foreach($key in $ref.Keys){
    $a=$start[$key];$b=$end[$key]
    Require ($a.父编号 -ceq $ref[$key].父编号 -and $b.父编号 -ceq $a.父编号) "父项变化 $key"
    $before=IsDone $a;$after=IsDone $b
    if($before){$startCount++}
    if($after){$endCount++}
    if($before -and !$after){$lost+=$key}
    Require ($left.ContainsKey($key) -eq !$after) "剩余表与总表不一致 $key"
    if(!$after){
        foreach($field in '状态','父编号','本轮证据'){Require ($left[$key].$field -ceq $b.$field) "未同步剩余表 $key"}
    }
    if(!$before -and $after){
        Require $plan.ContainsKey($key) "未预列任务 $key"
        Proof $key $plan[$key] $b $a $seen
        $gain+=$key
    }
 }
 foreach($key in $plan.Keys){
    $p=$plan[$key]
    Require ($p.负责人 -cmatch '^/root(?:/[a-z0-9_]+)?$' -and $p.分工边界与交付 -and $p.执行约束) "任务无负责人或执行边界 $key"
    Require (!(IsDone $start[$key])) "不得重复领取已通过项 $key"
    Require (($p.结论 -cin '待核验','推进中','受阻','通过') -and (($p.结论 -ceq '通过') -eq ($key -in $gain))) "任务单状态不实 $key"
 }
 $need=Threshold $startCount $endCount
 Require ($plan.Count -ge $need) "正式任务单不足 $need 项"
 $delta=$endCount-$startCount
 $short=[Math]::Max(0,$need-$delta)
 "第 $Round 轮 | 正式 $startCount → $endCount / 116 | 新增 $($gain.Count) | 重开 $($lost.Count) | 净增 $delta / $need | 缺 $short | 余 $($left.Count)"
 "新增编号：$(($gain|Sort-Object)-join '、')"
 $left.Values|Group-Object 类别|Sort-Object Name|ForEach-Object {"$($_.Name)：$($_.Count)"}
 if($SelfTest){
    Reject '零增量' {Progress 41 41}
    Reject '功能数代替净增（净增14）' {Progress 41 55}
    Reject '剩余不足15而未清零' {Progress 110 115}
    Reject '回退伪作新增' {Progress 41 40}
    Reject '编号重复' {Index @($a,$a) $ref}
    Reject '降低验收要求' {$bad=$a.PSObject.Copy();$bad.验收证据要求='编译即可';Index @($bad) $ref}
    Reject '没有正式证据' {Proof $key $p $a $a @{}}
    Progress 41 56;Progress 41 61;Progress 110 116
    'PASS 门槛自测：净增15、20及最终清零；不写真实台账'
 }
 foreach($file in $inputHashes.Keys){Require ((Get-FileHash -LiteralPath $file).Hash -ceq $inputHashes[$file]) "核对期间文件发生变化：$file"}
 Require (!$Seal -or !$StatusOnly) '状态预览不得封账'
 if($StatusOnly){if($short){'未达标：只读进度，不得结项'};return}
 Progress $startCount $endCount
 if($Seal){
    $out="evidence/progress-$Round.seal.json"
    $next="docs/第$($Round+1)轮验收基线.csv"
    Require (!(Test-Path $out) -and !(Test-Path $next)) '禁止重封或覆盖既有基线'
    $hash=$inputHashes[$table]
    $record=[ordered]@{Round=$Round;Start=$startCount;End=$endCount;Before=$pin;After=$hash;Items=$gain;Sheet=$inputHashes[$sheet]}
    if($endCount -lt 116){[IO.File]::Copy((Resolve-Path $table).Path,(Join-Path $PWD.Path $next),$false)}
    $record|ConvertTo-Json|Out-File -LiteralPath $out -Encoding utf8 -NoClobber
 }
 "PASS 正式净增门槛；证据是否满足原场景仍须逐项复核"
}finally{Pop-Location}
