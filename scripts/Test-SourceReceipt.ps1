param([switch]$Online,[string]$Source='girigiri愛動漫')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$old=@($env:XUJI_FFMPEG,$env:XUJI_FLOW_ONLY,$env:XUJI_FLOW_TEST_OUTPUT,$env:XUJI_ORDERED)
try{
 $env:XUJI_FFMPEG=(Get-Command ffmpeg.exe).Source
 if(!$Online){
   dotnet run --project "$root/tests/Xuji.Tests" -c Release --no-restore -- --segment-check
   if($LASTEXITCODE){throw '离线测试失败'}
   return
 }
 $env:XUJI_FLOW_ONLY=$Source
 $env:XUJI_ORDERED=$null
 $env:XUJI_FLOW_TEST_OUTPUT=Join-Path $root ("artifacts/check-"+[guid]::NewGuid().ToString('N'))
 Write-Host $env:XUJI_FLOW_TEST_OUTPUT
 dotnet run --project "$root/tests/Xuji.UiTests" -c Release --no-restore -- --flow-live 冷淡的佐藤同学只对我撒娇
 if($LASTEXITCODE -or !(Test-Path $env:XUJI_FLOW_TEST_OUTPUT) -or !(Get-ChildItem $env:XUJI_FLOW_TEST_OUTPUT -Recurse -Filter source.mp4)){throw '未下载完整正片，请查看上方站点结果'}
}finally{
 $env:XUJI_FFMPEG,$env:XUJI_FLOW_ONLY,$env:XUJI_FLOW_TEST_OUTPUT,$env:XUJI_ORDERED=$old
}
