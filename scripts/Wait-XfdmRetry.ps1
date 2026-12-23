$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$dir=New-Item -ItemType Directory ("artifacts/xfdm-retry-"+(Get-Date -Format yyyyMMdd-HHmmss))
$log=Join-Path $dir.FullName '状态.txt'
function Record([string]$text){Add-Content $log "$(Get-Date -Format s) $text" -Encoding utf8}
function Direct{
 $v=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
 $tun=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|Where-Object {$_.Name -eq 'FlClash' -and $_.OperationalStatus -eq 'Up'}
 return $v.ProxyEnable -eq 0 -and !$tun
}
$due=(Get-Date).AddMinutes(46)
Record "等待播放接口限流窗口结束，目标时间 $($due.ToString('s'))"
while((Get-Date) -lt $due){Start-Sleep 20}
while(!(Direct)){
 if((Get-Date) -gt $due.AddHours(2)){Record '两小时内未恢复直连，结束';exit}
 Start-Sleep 10
}
Record '限流窗口已结束且当前直连，开始单次测试'
$env:XUJI_FFMPEG=(Get-Command ffmpeg.exe).Source
$env:XUJI_FLOW_ONLY='xfdmnext'
$env:XUJI_FLOW_TEST_OUTPUT=Join-Path $dir.FullName 'xfdmnext'
$env:XUJI_PLAY_DEBUG=Join-Path $dir.FullName 'debug'
dotnet artifacts/upstream-tool-final/Xuji.UiTests.dll --flow-live 冷淡的佐藤同学只对我撒娇 *> (Join-Path $dir.FullName 'xfdmnext.log')
$file=Get-ChildItem (Join-Path $dir.FullName 'xfdmnext') -Filter source.mp4 -Recurse -ErrorAction SilentlyContinue|Select-Object -First 1
if($file){Record "下载完成 $(ffprobe -v error -show_entries stream=codec_name,width,height:format=duration -of csv=p=0 $file.FullName) SHA256=$((Get-FileHash $file.FullName).Hash)"}else{Record "未下载完成：$(Get-Content (Join-Path $dir.FullName 'xfdmnext.log') -Tail 1)"}
Record '本轮结束'
