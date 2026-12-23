param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Package).Path
$core=Join-Path $folder 'Xuji.Core.dll'
$meta=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($core)).CustomAttributes |
    Where-Object { $_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'XujiStudioSeedSha' }
if(!$meta){throw 'Missing XujiStudioSeedSha: this build selects OfflinePreview, not Studio.'}
$seed=(Get-FileHash -LiteralPath (Join-Path $folder 'initial.db')).Hash
if($seed -cne $meta.ConstructorArguments[1].Value){throw 'Studio seed digest mismatch'}
if((Get-FileHash $core).Hash -ne (Get-FileHash (Join-Path $folder 'worker/Xuji.Core.dll')).Hash){throw 'Desktop and Worker use different Core builds'}
$version=[Diagnostics.FileVersionInfo]::GetVersionInfo($core).ProductVersion
foreach($file in 'Xuji.Desktop.exe','Xuji.Desktop.dll','worker/Xuji.Worker.exe','worker/Xuji.Worker.dll'){
    if([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $folder $file)).ProductVersion -ne $version){throw "Wrong version of $file"}
}
foreach($file in 'creator-titles.json','tracking-report.json','LICENSE-QRCoder.txt','coreclr.dll','worker/coreclr.dll'){
    if(!(Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)){throw "Missing $file"}
}
"PASS Studio seed verified, Desktop and Worker $version match, self-contained runtimes and resources present"
