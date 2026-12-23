$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$dir=Join-Path $PWD 'artifacts/direct-1219'
New-Item -ItemType Directory -Force $dir|Out-Null
function Write-ReceiptStatus([string]$message){Add-Content -LiteralPath "$dir/status.txt" -Value "$(Get-Date -Format s) $message" -Encoding utf8}
function Test-ProxyEnabled { $v=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'; return ($v.ProxyEnable -eq 1 -or [bool]$v.AutoConfigURL) }
try{
 Write-ReceiptStatus '等待系统代理关闭，最多12小时，单次测试'
 $deadline=(Get-Date).AddHours(12)
 while(Test-ProxyEnabled){if((Get-Date) -ge $deadline){Write-ReceiptStatus '未检测到关闭，已到期';exit};Start-Sleep 3}
 Start-Sleep 2
 if(Test-ProxyEnabled){Write-ReceiptStatus '系统代理已重新开启，退出';exit}
 Write-ReceiptStatus '已检测系统代理关闭，开始测试'
 $env:XUJI_FFMPEG=(Get-Command ffmpeg.exe).Source
 $env:XUJI_FLOW_TEST_OUTPUT=$dir
 $env:XUJI_ORDERED=$null
 $env:NO_PROXY='*'
 $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--no-proxy-server'
 dotnet artifacts/DefaultProbe/bin/Release/net10.0/Xuji.Tests.dll --first *> "$dir/first.log"
 foreach($name in 'xfdmnext','AGE动漫','Fantuan'){
   if(Test-ProxyEnabled){Write-ReceiptStatus '代理已恢复，未继续发起新测试';break}
   Write-ReceiptStatus "$name 开始"
   $env:XUJI_FLOW_ONLY=$name
   dotnet artifacts/direct-tool-1219/Xuji.UiTests.dll --flow-live 冷淡的佐藤同学只对我撒娇 *> "$dir/$name.log"
   Write-ReceiptStatus "$name 结束，代理开启=$(Test-ProxyEnabled)，$(Get-Content "$dir/$name.log" -Tail 1)"
 }
 foreach($file in Get-ChildItem $dir -Recurse -Filter source.mp4){Write-ReceiptStatus "$($file.FullName) $(ffprobe -v error -show_entries stream=codec_name,width,height:format=duration -of csv=p=0 $file.FullName) SHA256=$((Get-FileHash $file.FullName).Hash)"}
 Write-ReceiptStatus '本轮结束'
}catch{Write-ReceiptStatus $_.Exception.Message;exit 1}
