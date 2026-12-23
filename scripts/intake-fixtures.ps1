param([Parameter(Mandatory)][string]$Ffmpeg)
$ErrorActionPreference='Stop'
$folder=Join-Path (Split-Path $PSScriptRoot) ('artifacts/offline-demo-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder|Out-Null
foreach($part in @('正片','尾段')){
 $video=if($part -eq '正片'){'testsrc2=size=640x360:rate=24'}else{'smptebars=size=640x360:rate=24'}
 $seconds=if($part -eq '正片'){4}else{1}
 $tone=if($part -eq '正片'){440}else{660}
 $file=Join-Path $folder ($part+'.mp4')
 & $Ffmpeg -nostdin -v error -n -f lavfi -i $video -f lavfi -i "sine=frequency=$($tone):sample_rate=48000" -t $seconds -c:v libx264 -pix_fmt yuv420p -af volume=0.15 -c:a aac $file
 if($LASTEXITCODE){throw "Failed to create $part"}
}
Write-Output $folder
