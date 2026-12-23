param([switch]$SelfContained,[string]$Output="artifacts/preview")
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 $sc=if($SelfContained){'true'}else{'false'}
 dotnet run --project tests/Xuji.Tests -c Release
 if($LASTEXITCODE){throw 'Tests failed'}
 dotnet publish src/Xuji.Desktop -c Release -r win-x64 --self-contained $sc -o $Output
 if($LASTEXITCODE){throw 'Desktop publish failed'}
 dotnet publish src/Xuji.Worker -c Release -r win-x64 --self-contained $sc -o "$Output/worker"
 if($LASTEXITCODE){throw 'Worker publish failed'}
 Get-ChildItem $Output -Recurse -File | Get-FileHash | Export-Csv evidence/publish-hashes.csv -NoTypeInformation
} finally {Pop-Location}

