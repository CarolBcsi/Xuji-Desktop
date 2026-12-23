$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$dir=New-Item -ItemType Directory ("artifacts/network-samples-"+(Get-Date -Format yyyyMMdd-HHmmss))
$log=Join-Path $dir.FullName 'status.txt'
$until=(Get-Date).AddHours(2)
"等待系统代理和 FlClash 虚拟网卡都关闭，最多两小时" | Set-Content $log
while((Get-Date) -lt $until){
 $proxy=(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings').ProxyEnable
 $tun=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object {$_.Name -eq 'FlClash' -and $_.OperationalStatus -eq 'Up'}
 if(!$proxy -and !$tun){break}
 Start-Sleep 4
}
if((Get-Date) -ge $until){Add-Content $log '等待超时';exit}
$keyword=[uri]::EscapeDataString('冷淡的佐藤同学只对我撒娇')
$urls=@{age="https://www.agedm.io/search?query=$keyword";rice='https://next.xifanacg.com/anime/3454';play='https://next.xifanacg.com/anime/3454/play/204020?source=xfxf1';fan='https://acgfta.com/anime/12915'}
foreach($key in $urls.Keys){
 try{
  $result=Invoke-WebRequest -Uri $urls[$key] -TimeoutSec 12 -MaximumRedirection 0 -UserAgent 'Xuji/0.51'
  if($result.StatusCode -eq 200){[IO.File]::WriteAllBytes((Join-Path $dir.FullName "$key.html"),$result.RawContentStream.ToArray())}
  Add-Content $log "$key HTTP $($result.StatusCode)"
 }catch{Add-Content $log "$key 请求未成功"}
}
Add-Content $log '采样结束'
