$ErrorActionPreference='Stop'
$folder=Join-Path (Split-Path $PSScriptRoot) 'evidence/collection-fixtures'
New-Item -ItemType Directory -Force $folder|Out-Null
$now=[DateTimeOffset]::UtcNow
$data=[ordered]@{
 Account='offline-demo';Show='测试番';Season=2;Collection='123';Captured=$now.AddMinutes(-5).ToString('O')
 PageCount=2;Pages=@(1,2);ArchiveCount=7;MembersComplete=$true;MemberCount=5
 Archives=@(1,2,3,4,6,7,8|ForEach-Object {
  @{Aid=1000+$_; Bvid=('BV{0:D10}' -f $_); Episode=$_;State=$(if($_ -eq 6){'review'}else{'public'})}
 })
 Members=@(1008,1001,1004,1007,1002)
}
$data|ConvertTo-Json -Depth 5|Set-Content (Join-Path $folder 'before.json') -Encoding utf8NoBOM
$data.Members=@(1001,1002,1003,1004,1007,1008)
$data.MemberCount=6
$data.Captured=$now.ToString('O')
$data|ConvertTo-Json -Depth 5|Set-Content (Join-Path $folder 'after.json') -Encoding utf8NoBOM
