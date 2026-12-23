param([switch]$WaitForDirect,[switch]$FirstTwo,[switch]$Remaining)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$dir=New-Item -ItemType Directory ("artifacts/source-check-"+(Get-Date -Format yyyyMMdd-HHmmss))
$log=Join-Path $dir.FullName '状态.txt'
function Record-Result([string]$msg){Add-Content $log "$(Get-Date -Format s) $msg" -Encoding utf8}
function Get-ProxyState {
 $v=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
 $tun=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|Where-Object {$_.Name -eq 'FlClash' -and $_.OperationalStatus -eq 'Up'}
 return "系统代理=$($v.ProxyEnable) 网卡=$([bool]$tun)"
}
try{
 Record-Result (Get-ProxyState)
 if($WaitForDirect){
  Record-Result '等待系统代理及 FlClash 网卡关闭，最多两小时，单次运行'
  $until=(Get-Date).AddHours(2)
  while((Get-ProxyState) -ne '系统代理=0 网卡=False'){
   if((Get-Date) -ge $until){Record-Result '到期未启动';exit}
   Start-Sleep 4
  }
 }
 $env:XUJI_FFMPEG=(Get-Command ffmpeg.exe).Source
 $env:XUJI_ORDERED=$null
 $tool=(Resolve-Path artifacts/extra-tool-1620/Xuji.UiTests.dll).Path
 $jobs=@{}
 [string[]]$providers=@('原站 FSDM','xfdmnext'); if(!$FirstTwo){$providers+=@('AGE动漫','Fantuan')}
 if($Remaining){$providers=@('xfdmnext','动漫共和国(应该只是个蹭热度的网站)','花子动漫','萌道动漫','橘子动漫','路慢慢动漫','mutefun','嘀嗒影视','动漫KIKU','月之祠','akianime')}
 $pending=[System.Collections.Generic.Queue[string]]::new($providers)
 while($jobs.Count -or $pending.Count){
 while($pending.Count -and $jobs.Count -lt 4){
  $name=$pending.Dequeue()
  $title=if($name -eq '月之祠'){'海贼王女'}else{'冷淡的佐藤同学只对我撒娇'}
  $env:XUJI_FLOW_ONLY=$name
  $env:XUJI_FLOW_TEST_OUTPUT=Join-Path $dir.FullName $name
  $out=Join-Path $dir.FullName "$name.log"
  $jobs[$name]=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('"'+$tool+'" --flow-live '+$title) -WindowStyle Hidden -RedirectStandardOutput $out -RedirectStandardError "$out.err" -PassThru
  Record-Result "$name 启动"
 }

  Start-Sleep 3
  foreach($name in @($jobs.Keys)){
   if(!$jobs[$name].HasExited){continue}
   $file=Get-ChildItem (Join-Path $dir.FullName $name) -Filter source.mp4 -Recurse -ErrorAction SilentlyContinue|Select-Object -First 1
   $last=Get-Content (Join-Path $dir.FullName "$name.log") -Encoding utf8 -Tail 1
   Record-Result "$name $last $(Get-ProxyState)"
   if($file){Record-Result "$name $(ffprobe -v error -show_entries stream=codec_name,width,height:format=duration -of csv=p=0 $file.FullName) SHA256=$((Get-FileHash $file.FullName).Hash)"}
   $jobs.Remove($name)
  }
 }
 Record-Result '本轮结束'
}catch{Record-Result $_.Exception.Message;exit 1}



