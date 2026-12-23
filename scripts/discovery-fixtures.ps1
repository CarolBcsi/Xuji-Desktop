$ErrorActionPreference='Stop'
$folder=Join-Path (Split-Path $PSScriptRoot) ('evidence/catalog-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $folder|Out-Null
$stamp=[DateTimeOffset]::UtcNow
$today=(([int]$stamp.ToOffset([TimeSpan]::FromHours(8)).DayOfWeek+6)%7)+1
$items=@(
 @{Id='OfflineMoon';Title='离线样例 · 月';Region='日本';Season=2;Weekday=$today;Status='ok'},
 @{Id='OfflineStar';Title='离线样例 · 星';Region='';Season=1;Weekday=($today%7)+1;Status='ok'}
)
foreach($item in $items){
 $data=$item.Clone()
 $data.Episodes=@(1,2,3,4,5)
 $data.Local=@(1,2,4)
 $data.Rendered=@(1,2)
 $data.Published=@(1)
 $data.Review=@(2)
 $data|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8NoBOM (Join-Path $folder ("detail-"+$data.Id+"-"+$data.Season+".json"))
}
@{Site='Fixture';Lane='main';Days=@(1,2,3,4,5,6,7);Captured=$stamp.ToString('O');Entries=$items}|ConvertTo-Json -Depth 6|Set-Content -Encoding utf8NoBOM (Join-Path $folder 'catalog.json')
Write-Output $folder
