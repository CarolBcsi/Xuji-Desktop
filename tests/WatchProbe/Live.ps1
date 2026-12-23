$ErrorActionPreference='Stop'
$project=Resolve-Path "$PSScriptRoot/WatchProbe.csproj"
dotnet build $project -c Debug --no-restore -v:q
if($LASTEXITCODE -ne 0){throw "Build failed"}
$root=[IO.Directory]::CreateTempSubdirectory('Xuji-LiveProbe-').FullName
$bin=Join-Path $root 'app'
New-Item -ItemType Directory -Path $bin,(Join-Path $root '下载'),(Join-Path $root '番剧_拼接')|Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/../../../快速上传.mp4" -Destination $root
Copy-Item -Path "$PSScriptRoot/bin/Debug/net10.0/*" -Destination $bin -Recurse
Write-Output $root
& "$bin/Xuji.Tests.exe" (Get-Command ffmpeg).Source --giri
if($LASTEXITCODE -ne 0){throw "Live test incomplete"}
