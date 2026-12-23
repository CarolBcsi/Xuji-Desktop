$ErrorActionPreference='Stop'
$workerProject="$PSScriptRoot/../../src/Xuji.Worker"
dotnet build $workerProject -c Release --no-restore -v:q
if($LASTEXITCODE -ne 0){throw "Worker build failed"}
dotnet build "$PSScriptRoot/FlowDesktopCheck.csproj" -c Debug -v:q -p:NuGetAudit=false
if($LASTEXITCODE -ne 0){throw "Desktop check build failed"}
$root=[IO.Directory]::CreateTempSubdirectory("Xuji-FlowDesktop-").FullName
$bin=Join-Path $root 'ui'
$worker=Join-Path $root 'engine'
New-Item -ItemType Directory -Path $bin,$worker,(Join-Path $root '下载'),(Join-Path $root '番剧_拼接')|Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/../../../快速上传.mp4" -Destination $root
Copy-Item -Path "$PSScriptRoot/bin/Debug/net10.0-windows/*" -Destination $bin -Recurse
Copy-Item -Path "$workerProject/bin/Release/net10.0/*" -Destination $worker -Recurse -Exclude 'win-x64','publish'
Write-Output $root
& "$bin/Xuji.UiTests.exe" (Get-Command ffmpeg).Source
if($LASTEXITCODE -ne 0){throw "Desktop check failed"}
